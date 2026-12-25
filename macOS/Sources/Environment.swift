import AppKit

extension Profile {
    var environmentColor: NSColor? {
        switch environment {
        case "正式": return .systemRed
        case "测试": return Ink.amber
        case "开发": return Ink.teal
        default: return nil
        }
    }

    var environmentPrefix: String {
        guard let environment, environmentColor != nil else { return "" }
        return "【\(environment)】"
    }

    var displayName: String { environmentPrefix + name }

    func location(_ schema: String) -> String {
        let path = kind == .sqlServer || kind == .postgres ? [database, schema] : [schema]
        return ([displayName] + path.filter { !$0.isEmpty }).joined(separator: " / ")
    }
}
