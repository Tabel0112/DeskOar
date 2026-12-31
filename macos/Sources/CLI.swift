import CryptoKit
import Darwin
import Foundation

// Each invocation exchanges one bounded JSON line over a local, same-user socket.
// The session owns the actual MCPServer, desktop handles and managed browser.
enum CLI {
    private static let limit = 1_048_576
    private static let usage = NativeError("Usage: deskoar --cli [--session NAME] list | schema TOOL | TOOL [JSON|-] | close", code:"INVALID_ARGUMENT")
    private static let unavailable = NativeError("Cannot access the local DeskOar session.", code:"SESSION_UNAVAILABLE")
    private static let uncertain = NativeError("Session disconnected. Check state before retrying. Never replay automatically.", code:"SESSION_DISCONNECTED", outcome:"unknown")

    private static func validate(_ name: String) throws {
        guard (1...32).contains(name.utf8.count), name.utf8.allSatisfy({
            (65...90).contains($0) || (97...122).contains($0) || (48...57).contains($0) || $0 == 45 || $0 == 95
        }) else { throw NativeError("Use 1–32 ASCII letters, digits, _ or - for the session name.",code:"INVALID_ARGUMENT") }
    }

    private static func read(_ stream: FileHandle, max: Int, line: Bool) throws -> Data {
        var data = Data()
        var buffer = [UInt8](repeating:0,count:65536)
        while data.count <= max {
            let count = Darwin.read(stream.fileDescriptor,&buffer,min(max+1-data.count,65536))
            if count == -1 && errno == EINTR { continue }
            guard count > 0 else {
                if count == 0 && !line { return data }
                throw uncertain
            }
            data.append(buffer,count:count)
            if line && data.last == 10 { return data }
        }
        throw NativeError("Input exceeds 1 MiB.", code:"INVALID_ARGUMENT")
    }

    private static func encode(_ value: Any) throws -> Data {
        var data = try JSONSerialization.data(withJSONObject:value, options:.withoutEscapingSlashes)
        data.append(10)
        return data
    }

    @MainActor static func run(_ arguments: [String]) -> Never {
        func finish(_ result: Any, _ code: Int32) -> Never {
            do { try FileHandle.standardOutput.write(contentsOf:encode(result)) }
            catch { exit(1) }
            exit(code)
        }
        var args = arguments[...]
        var session = "default"
        do {
            if args.first == "--session" {
                args.removeFirst()
                guard let name = args.popFirst() else { throw usage }
                try validate(name)
                session = name
            }
            guard let command = args.popFirst(), args.count <= 1 else { throw usage }
            if command == "list" && args.isEmpty { finish(coreTools.map(\.name),0) }
            if command == "schema" {
                guard let name = args.first, let tool = coreTools.first(where:{ $0.name == name }) else { throw usage }
                finish(tool.schema,0)
            }
            guard (command == "close" && args.isEmpty) || coreTools.contains(where:{ $0.name == command }) else { throw usage }
            let input = try args.first == "-" ? read(.standardInput,max:limit,line:false) : Data((args.first ?? "{}").utf8)
            guard input.count <= limit, !input.contains(0), String(data:input,encoding:.utf8) != nil,
                  let params = try? JSONSerialization.jsonObject(with:input) as? Object else {
                throw NativeError("Expected one UTF-8 JSON object of at most 1 MiB.", code:"INVALID_ARGUMENT")
            }
            let request = try encode(["name":command,"arguments":params] as Object)
            guard let channel = try connect(session, start:command != "close") else { finish(["closed":true],0) }
            // Never reconnect after sending any part of a command.
            do {
                try channel.write(contentsOf:request)
                let data = try read(channel,max:64*1024*1024,line:true)
                guard let response = try JSONSerialization.jsonObject(with:data) as? Object,
                      let state = response["state"] as? Object, let failed = response["isError"] as? Bool else { throw uncertain }
                finish(state,failed ? 1 : 0)
            } catch { throw uncertain }
        } catch {
            let error = error as? NativeError ?? unavailable
            finish(["code":error.code,"message":error.localizedDescription,"outcome":error.outcome], error.code == "INVALID_ARGUMENT" ? 2 : 1)
        }
    }

    // Separate executable builds and case-sensitive names even on default APFS.
    private static func directory(_ name: String) throws -> String {
        try validate(name)
        guard let path = Bundle.main.executableURL?.resolvingSymlinksInPath().path else { throw unavailable }
        var binary = stat()
        guard stat(path,&binary) == 0 else { throw unavailable }
        let key = "\(path):\(binary.st_ino):\(deskOarVersion):\(name)"
        let digest = SHA256.hash(data:Data(key.utf8)).prefix(16).map { String(format:"%02x",$0) }.joined()
        let folder = "/private/tmp/deskoar-\(geteuid())-\(digest)"
        var info = stat()
        guard mkdir(folder,0o700) == 0 || errno == EEXIST, lstat(folder,&info) == 0,
              info.st_mode & S_IFMT == S_IFDIR, info.st_uid == geteuid(), info.st_mode & 0o077 == 0
        else { throw unavailable }
        return folder
    }

    private static func endpoint(_ folder: String, listen: Bool) throws -> FileHandle? {
        var address = sockaddr_un()
        let path = folder + "/cli"
        let bytes = Array(path.utf8) + [UInt8(0)]
        guard bytes.count <= MemoryLayout.size(ofValue:address.sun_path) else { throw unavailable }
        address.sun_family = sa_family_t(AF_UNIX)
        address.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
        withUnsafeMutableBytes(of:&address.sun_path) { $0.copyBytes(from:bytes) }
        let fd = socket(AF_UNIX,SOCK_STREAM,0)
        guard fd >= 0 else { throw unavailable }
        let handle = FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        let length = socklen_t(address.sun_len)
        let result = withUnsafePointer(to:&address) { ptr in
            ptr.withMemoryRebound(to:sockaddr.self,capacity:1) {
                listen ? Darwin.bind(fd,$0,length) : Darwin.connect(fd,$0,length)
            }
        }
        if result != 0 && !listen && (errno == ENOENT || errno == ECONNREFUSED) { return nil }
        guard result == 0 else { throw unavailable }
        if listen {
            guard chmod(path,0o600) == 0, Darwin.listen(fd,32) == 0 else { throw unavailable }
        } else { try configure(fd,timeout:120) }
        return handle
    }

    private static func configure(_ fd:Int32, timeout:Int) throws {
        var uid:uid_t = 0, gid:gid_t = 0, duration = timeval(tv_sec:timeout,tv_usec:0)
        let size = socklen_t(MemoryLayout<timeval>.size)
        guard getpeereid(fd,&uid,&gid) == 0, uid == geteuid(),
              fcntl(fd,F_SETNOSIGPIPE,1) == 0,
              setsockopt(fd,SOL_SOCKET,SO_RCVTIMEO,&duration,size) == 0,
              setsockopt(fd,SOL_SOCKET,SO_SNDTIMEO,&duration,size) == 0 else { throw unavailable }
    }

    private static func connect(_ name: String, start: Bool) throws -> FileHandle? {
        let folder = try directory(name)
        if let socket = try endpoint(folder,listen:false) { return socket }
        guard start else { return nil }
        let process = Process()
        process.executableURL = Bundle.main.executableURL
        process.arguments = ["--cli-session",name]
        process.currentDirectoryURL = URL(fileURLWithPath:"/")
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        let deadline = DispatchTime.now() + .seconds(5)
        repeat {
            usleep(10_000)
            if let socket = try endpoint(folder,listen:false) { return socket }
        } while DispatchTime.now() < deadline
        throw unavailable
    }

    final class Listener: Sendable {
        private let folder:String
        private let lease:Int32
        private let socket:FileHandle
        init(_ name:String) throws {
            folder = try directory(name)
            lease = open(folder,O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
            guard lease >= 0 else { throw unavailable }
            do {
                // Only the lifetime lease holder may clear a stale socket.
                guard flock(lease,LOCK_EX | LOCK_NB) == 0 else { throw unavailable }
                let path = folder + "/cli"
                var info = stat()
                if lstat(path,&info) == 0 {
                    guard info.st_mode & S_IFMT == S_IFSOCK, info.st_uid == geteuid(), unlink(path) == 0 else { throw unavailable }
                }
                guard let handle = try endpoint(folder,listen:true) else { throw unavailable }
                socket = handle
            } catch { close(lease); throw error }
        }

        // Called once by the serial consumer after the final accept. Release
        // the lease before acknowledging close, so the next process can start.
        func finish() {
            try? socket.close()
            unlink(folder + "/cli")
            rmdir(folder)
            close(lease)
        }

        func next() throws -> Client? {
            let fd = socket.fileDescriptor
            var event = pollfd(fd:fd,events:Int16(POLLIN),revents:0)
            let ready = poll(&event,1,300_000)
            if ready == 0 { return nil }
            guard ready > 0 else { throw unavailable }
            let client = accept(fd,nil,nil)
            guard client >= 0 else { throw unavailable }
            let handle = FileHandle(fileDescriptor:client,closeOnDealloc:true)
            try configure(client,timeout:3)
            let input = try read(handle,max:2*limit,line:true)
            guard let msg = try JSONSerialization.jsonObject(with:input) as? Object,
                  let name = msg["name"] as? String, let args = msg["arguments"] as? Object,
                  name != "close" || args.isEmpty else { throw usage }
            return Client(handle,name,args)
        }
    }

    final class Client {
        let request: Object
        let closing: Bool
        let socket: FileHandle
        init(_ socket:FileHandle, _ name:String, _ args:Object) {
            self.socket = socket
            closing = name == "close"
            let params:Object = ["name":closing ? "desk_release" : name,"arguments":args]
            request = ["jsonrpc":"2.0","id":1,"method":"tools/call","params":params]
        }
        // A disconnected caller must not leave a queued action behind. A
        // client sends exactly one line, so further readability means EOF or
        // a protocol violation. Duplicate the fd until Dispatch stops watching.
        func watchDisconnect(_ cancel:@escaping @Sendable () -> Void) -> DispatchSourceRead? {
            let fd = dup(socket.fileDescriptor)
            guard fd >= 0 else { cancel(); return nil }
            var event = pollfd(fd:fd,events:Int16(POLLIN),revents:0)
            guard poll(&event,1,0) == 0 else { close(fd); cancel(); return nil }
            let source = DispatchSource.makeReadSource(fileDescriptor:fd,queue:.global())
            source.setEventHandler(handler:cancel)
            source.setCancelHandler { close(fd) }
            source.resume()
            return source
        }

        func reply(_ message:Object) {
            var state:Object = ["code":"SESSION_ERROR","message":"Check state before retrying.","outcome":"unknown"]
            var failed = true
            if let result = message["result"] as? Object, let structured = result["structuredContent"] as? Object {
                failed = result["isError"] as? Bool ?? true
                state = closing && !failed ? ["closed":true] : structured
                if let content = result["content"] as? [[String:String]] {
                    state["png"] = content.first { $0["type"] == "image" }?["data"]
                }
            }
            try? socket.write(contentsOf:encode(["state":state,"isError":failed] as Object))
            try? socket.close()
        }
    }
}
