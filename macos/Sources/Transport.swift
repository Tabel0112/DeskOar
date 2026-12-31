import Foundation

// String "1" and numeric 1 are different MCP request IDs.
enum RequestID: Equatable {
    case number(NSNumber), string(String)
    init?(_ raw: Any?) {
        if let n = raw as? NSNumber, CFGetTypeID(n) != CFBooleanGetTypeID() { self = .number(n) }
        else if let s = raw as? String { self = .string(s) }
        else { return nil }
    }
}

// Read cancellation off the main actor, including while a synchronous AX call is
// in progress. Only the serial consumer below is allowed to touch the desktop.
final class Transport: @unchecked Sendable {
    private final class Request: @unchecked Sendable {
        let raw: Any?
        let id: RequestID?
        let isStop: Bool
        // Mutable fields are protected by Transport.lock.
        var cancelled = false
        var task: Task<Object?, Never>?

        let client: CLI.Client?
        init(_ raw: Any?, client: CLI.Client? = nil) {
            self.raw = raw
            self.client = client
            let msg = raw as? Object
            let params = msg?["params"] as? Object
            let args = (params?["arguments"] ?? Object()) as? Object
            id = msg?["jsonrpc"] as? String == "2.0" && msg?["method"] as? String == "tools/call"
                ? RequestID(msg?["id"]) : nil
            isStop = id != nil && params?["name"] as? String == "desk_stop" && args?.isEmpty == true
        }
    }

    private let lock = NSLock()
    private var pending = [Request]()

    private func cancel(_ id: RequestID? = nil) {
        let tasks = lock.withLock {
            pending.filter { id == nil || $0.id == id }.compactMap { request in
                request.cancelled = true
                return request.task
            }
        }
        // Task.cancel() can invoke arbitrary cancellation handlers.
        for task in tasks { task.cancel() }
    }

    private func read(_ stream: AsyncStream<Request>.Continuation, listener: CLI.Listener?) {
        while true {
            let request: Request
            if let listener {
                do {
                    guard let client = try listener.next() else { break }
                    request = Request(client.request,client:client)
                } catch { continue }
            } else {
                guard let line = readLine() else { break }
                request = Request(try? JSONSerialization.jsonObject(with:Data(line.utf8),options:.fragmentsAllowed))
            }
            if let message = request.raw as? Object, message["jsonrpc"] as? String == "2.0",
               message["id"] == nil, message["method"] as? String == "notifications/cancelled",
               let params = message["params"] as? Object, let id = RequestID(params["requestId"]) {
                cancel(id)
                continue
            }
            if request.isStop || request.client?.closing == true { cancel() }
            if request.id != nil && !request.isStop {
                lock.withLock { pending.append(request) }
            }
            if case .dropped = stream.yield(request) {
                // Fail closed on a flooded transport. Never silently drop a stop.
                cancel()
                stream.finish()
                return
            }
            if request.client?.closing == true {
                stream.finish()
                return
            }
        }
        cancel()
        stream.finish()
    }

    @MainActor func run(_ server: MCPServer, listener: CLI.Listener? = nil) async -> Bool {
        // The client may close its response pipe while our browser is alive.
        // Receive EPIPE instead of a process-wide SIGPIPE so shutdown can run.
        let output = FileHandle.standardOutput
        _ = fcntl(output.fileDescriptor, F_SETNOSIGPIPE, 1)
        let requests = AsyncStream<Request>(bufferingPolicy:.bufferingOldest(128)) { stream in
            DispatchQueue(label:"deskoar.input").async { self.read(stream,listener:listener) }
        }
        for await request in requests {
            // No suspension before registering the task, so a cancellation
            // received while this call waited in the queue takes effect first.
            let task = Task { @MainActor in await server.handle(request.raw) }
            let cancelled = lock.withLock {
                request.task = task
                return request.cancelled
            }
            if cancelled { task.cancel() }
            let monitor: DispatchSourceRead?
            if let client = request.client, !request.isStop, !client.closing {
                monitor = client.watchDisconnect { task.cancel() }
            } else { monitor = nil }
            let response = await task.value
            monitor?.cancel()
            lock.withLock {
                pending.removeAll { $0 === request }
                request.task = nil
            }
            guard let response else { continue }
            if let client = request.client {
                if client.closing { listener?.finish() }
                client.reply(response)
                if client.closing { return true }
                continue
            }
            do {
                var bytes = try JSONSerialization.data(withJSONObject: response, options: .withoutEscapingSlashes)
                bytes.append(10)
                try output.write(contentsOf: bytes)
            } catch {
                cancel()
                return false
            }
        }
        listener?.finish()
        return true
    }
}
