import Darwin
import Foundation

// One deadline covers the entire operation, even if Chrome keeps sending events.
final class DomRequest: @unchecked Sendable {
    let deadline = DispatchTime.now() + .seconds(20)
    private let lock = NSLock()
    private var cancelled = false
    // Confined to the worker queue. Observation may fail after a write was
    // accepted. Never turn that into permission to repeat the original action.
    var dispatched = false

    func cancel() { lock.withLock { cancelled = true } }

    func check() throws {
        if lock.withLock({ cancelled }) { throw CancellationError() }
        guard DispatchTime.now() < deadline else { throw DomPipe.Failure.timeout }
    }
}

// All operations, including process reaping, run on the session's private serial queue.
final class DomPipe {
    enum Failure: Error { case closed, timeout, malformed }
    let browser: String
    let profileMode: String
    private let profile: URL
    private let lease: Int32
    var defaultProfile: String { profile.appendingPathComponent("Default").path }
    let pid: pid_t
    private let profileIdentity: stat
    private let input, output: Int32
    private var sequence = 0
    private var pending = Data()
    private let limit = 4 * 1024 * 1024

    private static func persistentProfile(_ browser: String) throws -> (URL, Int32) {
        let unsafe = NativeError("Cannot verify the dedicated DeskOar profile. Check folder permissions or use a temporary profile.", code:"PROFILE_UNAVAILABLE")
        let home = FileManager.default.homeDirectoryForCurrentUser
        let root = home.appendingPathComponent("Library/Application Support/DeskOar/Profiles/\(browser)")
        var path = ""
        var info = stat()
        for component in root.pathComponents.dropFirst() {
            path += "/" + component
            if lstat(path, &info) != 0 {
                guard errno == ENOENT, mkdir(path, 0o700) == 0, lstat(path, &info) == 0 else { throw unsafe }
            }
            guard info.st_mode & S_IFMT == S_IFDIR else { throw unsafe }
        }
        guard info.st_uid == geteuid(), info.st_mode & 0o077 == 0 else { throw unsafe }
        // Lock the directory itself. A stale marker must never block recovery.
        let fd = Darwin.open(root.path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard fd >= 0 else { throw unsafe }
        do {
            guard flock(fd, LOCK_EX | LOCK_NB) == 0 else {
                throw NativeError("Another DeskOar session owns this profile. Close it or use a temporary profile.", code:"PROFILE_IN_USE")
            }
            for item in ["Default","Local State"] {
                let file = root.appendingPathComponent(item)
                if lstat(file.path, &info) == 0 {
                    guard info.st_mode & S_IFMT == (item == "Default" ? S_IFDIR : S_IFREG),
                          info.st_uid == geteuid() else { throw unsafe }
                } else if errno != ENOENT { throw unsafe }
            }
            return (root, fd)
        } catch {
            Darwin.close(fd)
            throw error
        }
    }

    init(_ browser: String, _ mode: String, _ request: DomRequest) throws {
        let name: String
        switch browser {
        case "chrome": name = "Google Chrome"
        case "edge": name = "Microsoft Edge"
        default: throw NativeError("Unsupported browser.", code:"BROWSER_UNAVAILABLE")
        }
        let executable = "/Applications/\(name).app/Contents/MacOS/\(name)"
        guard FileManager.default.isExecutableFile(atPath: executable) else {
            throw NativeError("Install \(name) in /Applications.", code:"BROWSER_UNAVAILABLE")
        }

        let unavailable = NativeError("Cannot start isolated \(name).", code:"BROWSER_UNAVAILABLE")
        let directory: URL
        let lock: Int32
        if mode == "persistent" {
            (directory, lock) = try Self.persistentProfile(browser)
        } else {
            guard mode == "temporary" else { throw NativeError("Invalid profile.", code:"INVALID_ARGUMENT") }
            var path = Array(FileManager.default.temporaryDirectory.appendingPathComponent("DeskOar-XXXXXX").path.utf8CString)
            guard mkdtemp(&path) != nil else { throw unavailable }
            directory = URL(fileURLWithPath: String(cString: path), isDirectory: true)
            lock = -1
        }
        var started = false
        var toChild: [Int32] = [-1,-1], fromChild: [Int32] = [-1,-1]
        defer {
            Darwin.close(toChild[0])
            Darwin.close(fromChild[1])
            if !started {
                Darwin.close(toChild[1])
                Darwin.close(fromChild[0])
                if lock >= 0 { Darwin.close(lock) } else { try? FileManager.default.removeItem(at: directory) }
            }
        }
        var identity = stat()
        guard lstat(directory.path, &identity) == 0,
              pipe(&toChild) == 0, pipe(&fromChild) == 0,
              fcntl(toChild[1], F_SETNOSIGPIPE, 1) == 0,
              fcntl(toChild[1], F_SETFL, O_NONBLOCK) == 0,
              fcntl(fromChild[0], F_SETFL, O_NONBLOCK) == 0 else { throw unavailable }

        var actions: posix_spawn_file_actions_t?
        var attributes: posix_spawnattr_t?
        guard posix_spawn_file_actions_init(&actions) == 0 else { throw unavailable }
        defer { posix_spawn_file_actions_destroy(&actions) }
        guard posix_spawnattr_init(&attributes) == 0 else { throw unavailable }
        defer { posix_spawnattr_destroy(&attributes) }
        // Chromium reads fd 3, writes fd 4. No MCP streams or other open files pass through.
        guard posix_spawnattr_setflags(&attributes, Int16(POSIX_SPAWN_CLOEXEC_DEFAULT)) == 0,
              posix_spawn_file_actions_adddup2(&actions, toChild[0], 3) == 0,
              posix_spawn_file_actions_adddup2(&actions, fromChild[1], 4) == 0 else { throw unavailable }
        for fd in 0...Int32(2) {
            guard posix_spawn_file_actions_addopen(&actions, fd, "/dev/null", O_RDWR, 0) == 0 else { throw unavailable }
        }
        let args = [executable, "--user-data-dir=\(directory.path)", "--remote-debugging-pipe",
                    "--profile-directory=Default", "--enable-automation", "--disable-sync", "--no-first-run", "--no-default-browser-check",
                    "--disable-background-networking", "--window-size=1150,860", "about:blank"]
        let allowed = ["HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL", "PATH"]
        let env = ProcessInfo.processInfo.environment.filter { allowed.contains($0.key) }.map { "\($0)=\($1)" }
        let argv = args.map { strdup($0) } + [nil]
        let envp = env.map { strdup($0) } + [nil]
        defer { (argv + envp).forEach { free($0) } }
        var child: pid_t = 0
        try request.check()
        guard !argv.dropLast().contains(nil), !envp.dropLast().contains(nil),
              posix_spawn(&child, executable, &actions, &attributes, argv, envp) == 0 else { throw unavailable }
        started = true
        self.browser = browser
        profile = directory
        profileMode = mode
        lease = lock
        profileIdentity = identity
        pid = child
        output = toChild[1]
        input = fromChild[0]
    }

    func verify(_ request: DomRequest) throws {
        let result = try send(request, "Browser.getBrowserCommandLine")
        guard let args = result["arguments"] as? [String],
              args.contains("--user-data-dir=\(profile.path)"), args.contains("--remote-debugging-pipe") else {
            throw Failure.malformed
        }
    }

    func verifyProfile() throws {
        let directory = profile.appendingPathComponent("Default")
        let values = try? directory.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
        var current = stat()
        guard lstat(profile.path, &current) == 0, current.st_dev == profileIdentity.st_dev,
              current.st_ino == profileIdentity.st_ino, values?.isDirectory == true, values?.isSymbolicLink == false else {
            throw NativeError("Cannot verify an isolated browser profile.", code:"BROWSER_UNAVAILABLE")
        }
    }

    func shutdown() {
        defer {
            // If the profile was moved or replaced, leave the new occupant alone.
            var current = stat()
            if lease >= 0 { Darwin.close(lease) }
            else if lstat(profile.path, &current) == 0, current.st_dev == profileIdentity.st_dev,
               current.st_ino == profileIdentity.st_ino {
                try? FileManager.default.removeItem(at: profile)
            }
        }
        // Best effort graceful close, then signal only our still-unreaped child.
        let message = #"{"id":0,"method":"Browser.close"}"#.utf8CString
        _ = message.withUnsafeBytes { Darwin.write(output, $0.baseAddress!, $0.count) }
        Darwin.close(output)
        Darwin.close(input)
        for signal in [SIGTERM, SIGKILL] {
            for _ in 0..<(lease >= 0 ? 100 : 40) {
                let result = waitpid(pid, nil, WNOHANG)
                if result == pid || (result < 0 && errno == ECHILD) { return }
                usleep(20_000)
            }
            kill(pid, signal)
        }
        while waitpid(pid, nil, 0) < 0 && errno == EINTR {}
    }

    private func wait(_ fd: Int32, _ events: Int32, _ request: DomRequest) throws {
        var descriptor = pollfd(fd: fd, events: Int16(events), revents: 0)
        while true {
            try request.check()
            let count = poll(&descriptor, 1, 40)
            if count > 0 {
                guard descriptor.revents & descriptor.events != 0 else { throw Failure.closed }
                return
            }
            if count < 0 && errno != EINTR { throw Failure.closed }
        }
    }

    private func readFrame(_ request: DomRequest) throws -> Object {
        var start = pending.startIndex
        var chunk = [UInt8](repeating: 0, count: 32768)
        while true {
            try request.check()
            if let end = pending[start...].firstIndex(of: 0) {
                guard let object = (try? JSONSerialization.jsonObject(with: pending[..<end])) as? Object
                else { throw Failure.malformed }
                pending.removeSubrange(...end)
                return object
            }
            try wait(input, POLLIN, request)
            let count = Darwin.read(input, &chunk, chunk.count)
            if count < 0 && (errno == EAGAIN || errno == EINTR) { continue }
            guard count > 0 else { throw Failure.closed }
            guard pending.count + count <= limit else { throw Failure.malformed }
            start = pending.endIndex
            pending.append(contentsOf: chunk.prefix(count))
        }
    }

    func send(_ request: DomRequest, _ method: String, _ params: Object = [:],
              session: String? = nil, writing: Bool = false) throws -> Object {
        sequence += 1
        var message: Object = ["id":sequence, "method":method, "params":params]
        if let session { message["sessionId"] = session }
        var data = try JSONSerialization.data(withJSONObject: message)
        guard data.count < limit else { throw Failure.malformed }
        data.append(0)
        try data.withUnsafeBytes { bytes in
            var offset = 0
            while offset < bytes.count {
                try wait(output, POLLOUT, request)
                try request.check()
                let count = Darwin.write(output, bytes.baseAddress! + offset, bytes.count - offset)
                if count < 0 && (errno == EAGAIN || errno == EINTR) { continue }
                guard count > 0 else { throw Failure.closed }
                offset += count
            }
        }
        if writing { request.dispatched = true }
        while true {
            let frame = try readFrame(request)
            try request.check()
            guard frame["id"] as? Int == sequence else { continue }
            guard session == frame["sessionId"] as? String else { throw Failure.malformed }
            guard let value = frame["result"] as? Object else {
                throw NativeError("Browser command failed. Check tabs and read again before retrying.",
                                  code:request.dispatched ? "UNKNOWN_OUTCOME" : "CDP_ERROR",
                                  outcome:request.dispatched ? "unknown" : "failed")
            }
            return value
        }
    }
}
