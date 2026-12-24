import AppKit

enum Updates {
    private static let releases = "https://github.com/pyh233/MyDBConsoleLite/releases/"
    private static let downloads = URL(string: releases + "latest")!
    private final class NoRedirect: NSObject, URLSessionTaskDelegate {
        func urlSession(_ session: URLSession, task: URLSessionTask,
                        willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                        completionHandler: @escaping (URLRequest?) -> Void) {
            completionHandler(nil)
        }
    }

    static func latestTag(current: String) async throws -> String {
        var request = URLRequest(url: downloads, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 12)
        request.httpMethod = "HEAD"
        request.setValue("MyDBConsoleLite/\(current)", forHTTPHeaderField: "User-Agent")
        let session = URLSession(configuration: .ephemeral)
        defer { session.invalidateAndCancel() }
        let (_, response) = try await session.data(for: request, delegate: NoRedirect())
        let prefix = releases + "tag/"
        guard let http = response as? HTTPURLResponse, [301,302,303,307,308].contains(http.statusCode),
              let location = http.value(forHTTPHeaderField: "Location"), location.hasPrefix(prefix) else {
            throw URLError(.badServerResponse)
        }
        return String(location.dropFirst(prefix.count))
    }

    @MainActor private static var checking = false

    static func version(_ value: String) -> [Int]? {
        let pieces = value.split(separator: ".", omittingEmptySubsequences: false)
        let numbers = pieces.compactMap { Int($0) }
        guard numbers.count == 3, numbers.allSatisfy({ $0 >= 0 }),
              numbers.map(String.init).joined(separator: ".") == value else { return nil }
        return numbers
    }

    @MainActor static func check() {
        guard !checking, let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String,
              let local = version(current) else { return }
        checking = true
        Task {
            defer { checking = false }
            do {
                let tag = try await latestTag(current: current)
                guard tag.first == "v", let latest = version(String(tag.dropFirst())) else {
                    throw URLError(.cannotParseResponse)
                }
                if local.lexicographicallyPrecedes(latest) {
                    if ask("发现新版本 \(tag)", "当前版本为 \(current)。在 GitHub 查看更新内容和安装包？", accept: "前往下载") {
                        NSWorkspace.shared.open(downloads)
                    }
                } else {
                    warn("当前版本为 \(current)。", "已是最新版本")
                }
            } catch {
                warn("无法获取 GitHub 发布信息，请稍后重试。\n\(error.localizedDescription)", "检查更新失败")
            }
        }
    }
}
