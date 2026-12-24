import Foundation
import Security

struct SavedSQL: Codable {
    var id = UUID().uuidString
    var profile: String
    var schema: String
    var name: String
    var sql: String
}
enum Store {
    static var base = FileManager.default.urls(for:.applicationSupportDirectory,in:.userDomainMask).first!.appendingPathComponent("MyDBConsole Lite")
    static func read<T:Decodable>(_ name:String, _ fallback:T) -> T {
        guard let data = try? Data(contentsOf:base.appendingPathComponent(name)) else { return fallback }
        return (try? JSONDecoder().decode(T.self, from:data)) ?? fallback
    }
    @discardableResult static func save<T:Encodable>(_ value:T, _ name:String) -> Bool {
        do {
            try FileManager.default.createDirectory(at:base,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
            try JSONEncoder().encode(value).write(to:base.appendingPathComponent(name),options:.atomic)
        } catch { warn(error.localizedDescription,"无法保存设置"); return false }
        return true
    }
    static func key(_ id:String) -> [String:Any] {
        [kSecClass as String:kSecClassGenericPassword, kSecAttrService as String:"local.mydbconsole.lite",kSecAttrAccount as String:id]
    }
    static func password(_ id:String) -> String? {
        var query = key(id)
        query[kSecReturnData as String] = true
        var value:CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary, &value) == errSecSuccess, let data = value as? Data else { return nil }
        return String(data:data,encoding:.utf8)
    }
    static func setPassword(_ password:String?, id:String) throws {
        var query = key(id)
        let status:OSStatus
        if let password {
            let attr = [kSecValueData as String:Data(password.utf8)]
            let result = SecItemUpdate(query as CFDictionary, attr as CFDictionary)
            if result == errSecItemNotFound {
                query[kSecAttrLabel as String] = "MyDBConsole Lite"
                query[kSecValueData as String] = Data(password.utf8)
                status = SecItemAdd(query as CFDictionary,nil)
            } else { status = result }
        } else {
            status = SecItemDelete(query as CFDictionary)
            if status == errSecItemNotFound { return }
        }
        if status != errSecSuccess { throw DBError((SecCopyErrorMessageString(status,nil) as String?) ?? "钥匙串不可用") }
    }
    static let sampleSQL = """
    SELECT o.order_no AS 订单编号, c.name AS 客户名称, c.city AS 城市,
           p.name AS 商品名称, o.quantity AS 数量, o.amount AS 金额,
           o.status AS 订单状态, o.created_at AS 下单时间
    FROM orders o
    JOIN customers c ON c.id = o.customer_id
    JOIN products p ON p.id = o.product_id
    ORDER BY o.created_at DESC
    LIMIT 100;
    """
    static func demo() throws -> Profile {
        try FileManager.default.createDirectory(at:base,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
        let p = Profile(id:"demo",name:"本地示例",kind:.sqlite,database:base.appendingPathComponent("demo.sqlite").path)
        if FileManager.default.fileExists(atPath:p.database) { return p }
        let db = try SQLiteConnection(p,create:true)
        defer { db.close() }
        let sql = """
        BEGIN;
        CREATE TABLE customers(id INTEGER PRIMARY KEY, name TEXT NOT NULL, city TEXT, tier TEXT, joined_at DATE);
        CREATE TABLE products(id INTEGER PRIMARY KEY, name TEXT NOT NULL, category TEXT, price NUMERIC NOT NULL, stock INTEGER);
        CREATE TABLE orders(id INTEGER PRIMARY KEY, order_no TEXT UNIQUE NOT NULL, customer_id INTEGER REFERENCES customers(id), product_id INTEGER REFERENCES products(id), quantity INTEGER, amount NUMERIC, status TEXT, created_at DATETIME);
        CREATE INDEX idx_orders_date ON orders(created_at);
        CREATE TABLE payments(id INTEGER PRIMARY KEY, order_id INTEGER REFERENCES orders(id), channel TEXT, amount NUMERIC, paid_at DATETIME);
        CREATE TABLE shipments(id INTEGER PRIMARY KEY, order_id INTEGER REFERENCES orders(id), carrier TEXT, tracking_no TEXT);
        CREATE TABLE warehouses(id INTEGER PRIMARY KEY, name TEXT NOT NULL, city TEXT);
        INSERT INTO warehouses VALUES (1,'华东仓','杭州'),(2,'华南仓','深圳'),(3,'华北仓','天津');
        INSERT INTO customers VALUES (1,'林晓雨','杭州','金卡','2025-04-10'),(2,'周亦辰','上海','银卡','2025-07-14'),(3,'陈悦','南京','普通','2025-08-25'),(4,'顾文博','苏州','金卡','2025-11-02'),(5,'王可欣','成都','银卡','2026-01-17'),(6,'李嘉宁','深圳','普通','2026-03-21'),(7,'张远','武汉','金卡','2026-04-20'),(8,'杨舒','广州','银卡','2026-05-21'),(9,'郑云飞','北京','普通','2026-05-07');
        INSERT INTO products VALUES (1,'无线机械键盘','外设',499,126),(2,'降噪耳机','音频',899,61),(3,'桌面显示器支架','配件',239,45),(4,'蓝牙鼠标','外设',199,87),(5,'便携固态硬盘 1TB','存储',639,92),(6,'USB-C 扩展坞','配件',359,68),(7,'显示器挂灯','照明',279,45);
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<368)
        INSERT INTO orders SELECT i, printf('SO-2612-%04d',i), (i*5)%9+1, p.id, i%3+1, p.price*(i%3+1),
        CASE i%5 WHEN 0 THEN '待付款' WHEN 1 THEN '已发货' WHEN 2 THEN '处理中' ELSE '已完成' END,
        datetime('2026-12-22 16:42:18',printf('-%d minutes',(368-i)*79+i%13)) FROM n JOIN products p ON p.id=(i*3)%7+1;
        INSERT INTO payments SELECT id,id,CASE id%2 WHEN 0 THEN '微信支付' ELSE '支付宝' END,amount,datetime(created_at,'+3 minutes') FROM orders WHERE status<>'待付款';
        INSERT INTO shipments SELECT id,id,'顺丰速运',printf('SF1200%08d',id) FROM orders WHERE status IN ('已完成','已发货');
        CREATE VIEW order_summary AS SELECT status,COUNT(*) AS total,SUM(amount) AS amount FROM orders GROUP BY status;
        CREATE VIEW stock_list AS SELECT name,stock FROM products ORDER BY stock;
        COMMIT;
        """
        for statement in splitSQL(sql) { _ = try db.run(statement, limit:1) }
        return p
    }
}
