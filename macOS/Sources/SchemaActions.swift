import AppKit

// Structure changes are staged as editable SQL. Only the user's Run action sends them.
extension Console {
    func previewChange(_ session:Session, schema:String, title:String, sql:String) {
        guard sessions[session.profile.id] === session else { return }
        let page = launch(session,schema,sql:sql,title:title)
        page.setNote("SQL 预览    ·    检查无误后按 ⌘ Return 执行")
    }
    func schemaActions(_ menu:NSMenu, _ s:Session, _ node:Node) {
        let k = s.profile.kind
        guard !s.profile.readOnly else { return }
        if node.kind == .server, k != .sqlite {
            let title = k == .mysql ? "新建数据库" : "新建模式"
            menu.option(title + "…","cylinder.split.1x2") { [weak self] in
                if k == .mysql {
                    if let sql = TableDesigner.mysqlOptions(s, schema: "") {
                        self?.previewChange(s, schema: node.children.first?.title ?? "", title: title, sql: sql)
                    }
                    return
                }
                guard let name = prompt(title,"将创建一条可编辑的 SQL，运行后刷新连接树。")?.trimmingCharacters(in:.whitespacesAndNewlines), !name.isEmpty else { return }
                let sql = "CREATE SCHEMA " + k.id(name) + ";"
                self?.previewChange(s,schema:node.children.first?.title ?? "",title:title,sql:sql)
            }
        }
        guard let t = node.relation, !t.view else { return }
        let sub = NSMenu(title:"修改表结构")
        let parent = NSMenuItem(title:"修改表结构",action:nil,keyEquivalent:"")
        parent.submenu = sub; menu.addItem(parent)
        let target = t.ref(k)
        if k == .mysql {
            sub.option("修改引擎与字符集…", "gearshape") { [weak self] in self?.alterTableOptions(s,t) }
        }
        sub.option("重命名表…","pencil") { [weak self] in
            guard let name = prompt("重命名表","原表名  " + t.name,t.name)?.trimmingCharacters(in:.whitespacesAndNewlines), !name.isEmpty, name != t.name else { return }
            if k == .sqlServer {
                self?.previewChange(s, schema:t.schema, title:"重命名表", sql:"EXEC sys.sp_rename " + k.literal(target) + ", " + k.literal(name) + ", 'OBJECT';")
                return
            }
            let newName = k == .mysql ? k.id(t.schema) + "." + k.id(name) : k.id(name)
            self?.previewChange(s,schema:t.schema,title:"重命名表",sql:"ALTER TABLE " + target + " RENAME TO " + newName + ";")
        }
        sub.option("创建索引…","list.bullet.indent") { [weak self] in self?.createIndex(s,t) }
        sub.split()
        sub.option("生成删除表语句","trash") { [weak self] in
            self?.previewChange(s,schema:t.schema,title:"删除表",sql:"DROP TABLE " + target + ";")
        }
    }
    func alterTableOptions(_ session: Session, _ table: Relation) {
        guard !table.view, sessions[session.profile.id] === session,
              let sql = TableDesigner.mysqlOptions(session, schema: table.schema, table: table) else { return }
        previewChange(session, schema: table.schema, title: "表选项 · " + table.name, sql: sql)
    }
    func createIndex(_ s:Session, _ t:Relation) {
        guard !s.profile.readOnly else { return }
        let k = s.profile.kind, target = t.ref(k)
        s.submit({ try Catalog.fields($0,k,t) }) { [weak self] result in
            do {
                let fields = try result.get()
                guard !fields.isEmpty else { throw DBError("表中没有可用的字段。") }
                let name = input("默认按表名和字段名生成")
                let chosen = popup(fields.map{$0.name}).flex()
                let unique = NSButton(checkboxWithTitle:"唯一索引",target:nil,action:nil)
                let form = column([formLine("索引名",name),formLine("字段",chosen),formLine("",unique)],6)
                form.frame = NSRect(x:0,y:0,width:340,height:96)
                guard ask("创建索引","\(t.schema).\(t.name)",accept:"预览 SQL",accessory:form),
                      let field = chosen.titleOfSelectedItem else { return }
                let index = k.id(name.stringValue.isEmpty ? "idx_" + t.name + "_" + field : name.stringValue)
                let ddl = "CREATE " + (unique.state == .on ? "UNIQUE " : "") + "INDEX " + index +
                    " ON " + (k == .sqlite ? k.id(t.name) : target) + " (" + k.id(field) + ");"
                self?.previewChange(s,schema:t.schema,title:"创建索引",sql:ddl)
            } catch { warn(error.localizedDescription) }
        }
    }
}
