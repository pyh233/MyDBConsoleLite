import AppKit

// Resolve simple FROM/JOIN sources only. Never enumerate unrelated schemas
// or treat text typed into the editor as a trusted database identifier.
enum SQLCompletion {
    static func targets(_ sql: String, schema: String, qualifier: String?, known: [Relation], dialect: DBKind? = nil) -> [Relation] {
        guard !known.isEmpty, sql.utf8.count <= 65536 else { return [] }
        let raw = sql as NSString
        var tokens = [SQLToken]()
        lexSQL(sql, dialect: dialect) { if $0.kind != .comment { tokens.append($0) } }
        func identifier(_ i: Int) -> String? {
            guard tokens.indices.contains(i) else { return nil }
            let t = tokens[i]
            if t.kind == .word { return raw.substring(with:t.range) }
            guard t.kind == .quotedName, t.range.length >= 2 else { return nil }
            let value = raw.substring(with:t.range)
            guard let end = value.last, end == (value.first == "[" ? "]" : value.first) else { return nil }
            return String(value.dropFirst().dropLast()).replacingOccurrences(of: String(repeating:end,count:2),with:String(end))
        }
        var names = [String]()
        var hasSource = false
        let stop: Set<String> = ["ON","WHERE","JOIN","LEFT","RIGHT","INNER","OUTER","FULL","CROSS","ORDER","GROUP","OFFSET","LIMIT","UNION","SET","USING","HAVING"]
        for i in tokens.indices where ["FROM","JOIN","UPDATE"].contains(tokens[i].word) {
            hasSource = true
            var n = i+1
            guard var name = identifier(n) else { continue }
            if n+1 < tokens.count, tokens[n+1].word == "." {
                guard name == schema, let object = identifier(n+2) else { continue }
                name = object
                n += 2
            }
            n += 1
            if n < tokens.count && [".","("].contains(tokens[n].word) { continue }
            if n < tokens.count && tokens[n].word == "AS" { n += 1 }
            let alias = n < tokens.count && !stop.contains(tokens[n].word) ? identifier(n) : nil
            if let qualifier, qualifier.lowercased() != (alias ?? name).lowercased() { continue }
            if !names.contains(name) { names.append(name) }
            if names.count == 4 { break }
        }
        // A qualified source in another schema must not fall back to a local namesake.
        if let qualifier, !hasSource { names = [qualifier] }
        return names.compactMap { name in
            known.first { $0.schema == schema && $0.name == name }
        }
    }
}

extension Page {
    func requestFields(_ statement: String, qualifier: String?, reply: @escaping ([String]) -> Void) {
        cancelFields()
        guard app.fieldCompletion, job == nil, let node = app.schemaNode(session.profile.id, schema),
              node.ready else { reply([]); return }
        let sources = SQLCompletion.targets(statement, schema: schema, qualifier: qualifier, known: node.relations, dialect: session.profile.kind)
        var fields = [String](), missing = [Relation]()
        for source in sources {
            if let loaded = app.pages.first(where: { $0.session === session && $0.table == source && !$0.fields.isEmpty }) {
                fields += loaded.fields.prefix(512).map(\.name)
            } else { missing.append(source) }
        }
        guard !missing.isEmpty else { reply(fields); return }
        let s = session, generation = UUID()
        fieldRequest = generation
        fieldJob = s.submit({ db -> [String] in
            var names = fields
            for table in missing {
                try s.ensureRunning()
                names += try Catalog.fields(db,s.profile.kind,table).prefix(512).map(\.name)
            }
            return names
        }) { [weak self, weak node] response in
            guard let self, self.fieldRequest == generation else { return }
            self.fieldJob = nil
            guard self.session === s, self.app.current === self, let node,
                  self.app.schemaNode(s.profile.id,self.schema) === node, self.app.fieldCompletion else { return }
            reply((try? response.get()) ?? fields)
        }
    }

    func cancelFields() {
        guard let token = fieldJob else { return }
        fieldRequest = nil
        fieldJob = nil
        // Never abort a shared transaction because someone moved the caret.
        session.cancel(token, interrupt:false)
    }
}
