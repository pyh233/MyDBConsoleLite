#include "Network.h"
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <pthread.h>
#include <mysql.h>
#include <libpq-fe.h>

// Resolve only the selected client. An absent client must not break SQLite
// or the other network driver. The ABI-specific headers stay out of Swift.
#define MYSQL_SYMBOLS(X) \
    X(mysql_get_ssl_cipher) X(mysql_server_init) X(mysql_thread_init) X(mysql_thread_end) X(mysql_init) \
    X(mysql_options) X(mysql_real_connect) X(mysql_close) X(mysql_thread_id) \
    X(mysql_real_query) X(mysql_use_result) X(mysql_fetch_row) X(mysql_fetch_fields) \
    X(mysql_num_fields) X(mysql_fetch_lengths) X(mysql_free_result) X(mysql_errno) \
    X(mysql_error) X(mysql_field_count) X(mysql_affected_rows) X(mysql_next_result)
#define PG_SYMBOLS(X) \
    X(PQconnectdbParams) X(PQstatus) X(PQerrorMessage) X(PQfinish) X(PQsslInUse) \
    X(PQsendQueryParams) X(PQsetSingleRowMode) X(PQgetResult) X(PQresultStatus) \
    X(PQresultErrorMessage) X(PQcmdTuples) X(PQclear) X(PQnfields) X(PQfname) \
    X(PQftype) X(PQgetisnull) X(PQgetlength) X(PQgetvalue) X(PQntuples) \
    X(PQgetCancel) X(PQfreeCancel) X(PQcancel) X(PQgetCopyData) X(PQputCopyEnd) X(PQfreemem)

#define DECLARE(fn) static __typeof__(&fn) p_##fn;
MYSQL_SYMBOLS(DECLARE)
PG_SYMBOLS(DECLARE)
#define RESOLVE(fn) if (!(p_##fn = dlsym(handle, #fn))) return;
static pthread_once_t mysql_once = PTHREAD_ONCE_INIT, pg_once = PTHREAD_ONCE_INIT;
static bool mysql_ready, pg_ready;

static void load_mysql(void) {
    void *handle = dlopen("@executable_path/../Frameworks/libmariadb.3.dylib", RTLD_NOW | RTLD_LOCAL);
    if (!handle) return;
    MYSQL_SYMBOLS(RESOLVE)
    mysql_ready = p_mysql_server_init(0, NULL, NULL) == 0;
}

static void load_pg(void) {
    void *handle = dlopen("@executable_path/../Frameworks/libpq.5.dylib", RTLD_NOW | RTLD_LOCAL);
    if (!handle) return;
    PG_SYMBOLS(RESOLVE)
    pg_ready = true;
}

struct NDConnection {
    MYSQL *mysql;
    PGconn *pg;
    PGcancel *cancel;
    // KILL QUERY needs a separate connection. Never access the active
    // MYSQL handle on the cancellation thread.
    unsigned long thread_id;
    char *host, *user, *password;
    unsigned int port;
    bool ssl;
};

static bool fail(char *error, size_t capacity, const char *message) {
    if (capacity) snprintf(error, capacity, "%s", message && *message ? message : "数据库通信失败");
    return false;
}

static MYSQL *mysql_login(NDConnection *db, const char *database, char *error, size_t capacity) {
    MYSQL *conn = p_mysql_init(NULL);
    if (!conn) {
        fail(error, capacity, "无法初始化 MySQL 客户端");
        return NULL;
    }
    unsigned int timeout = 7, local = 0, protocol = MYSQL_PROTOCOL_TCP;
    my_bool preferTLS = 1, verify = db->ssl;
    // The shipped connector includes the authentication plugins. Never search
    // an environment-supplied directory for plugins requested by the server.
    if (p_mysql_options(conn, MYSQL_OPT_CONNECT_TIMEOUT, &timeout) ||
        p_mysql_options(conn, MYSQL_OPT_LOCAL_INFILE, &local) ||
        p_mysql_options(conn, MYSQL_OPT_PROTOCOL, &protocol) ||
        p_mysql_options(conn, MYSQL_SET_CHARSET_NAME, "utf8mb4") ||
        p_mysql_options(conn, MYSQL_PLUGIN_DIR, "/dev/null") ||
        p_mysql_options(conn, MYSQL_OPT_SSL_ENFORCE, &preferTLS) ||
        p_mysql_options(conn, MYSQL_OPT_SSL_VERIFY_SERVER_CERT, &verify) ||
        !p_mysql_real_connect(conn, db->host, db->user, db->password,
                              *database ? database : NULL, db->port, NULL, 0)) {
        fail(error, capacity, p_mysql_error(conn));
        p_mysql_close(conn);
        return NULL;
    }
    if (db->ssl && !p_mysql_get_ssl_cipher(conn)) {
        fail(error, capacity, "服务器未建立要求的 TLS 加密连接");
        p_mysql_close(conn);
        return NULL;
    }
    return conn;
}

static bool mysql_binary(const MYSQL_FIELD *f) {
    switch (f->type) {
        case MYSQL_TYPE_GEOMETRY: case MYSQL_TYPE_BIT: case MYSQL_TYPE_VECTOR:
            return true;
        case MYSQL_TYPE_STRING: case MYSQL_TYPE_VAR_STRING: case MYSQL_TYPE_VARCHAR:
        case MYSQL_TYPE_TINY_BLOB: case MYSQL_TYPE_MEDIUM_BLOB:
        case MYSQL_TYPE_LONG_BLOB: case MYSQL_TYPE_BLOB:
            return f->charsetnr == 63;
        default:
            return false;
    }
}

static bool mysql_execute(MYSQL *conn, const char *sql, void *context, NDReceiver receive,
                          int64_t *affected, char *error, size_t capacity) {
    if (p_mysql_real_query(conn, sql, strlen(sql)))
        return fail(error, capacity, p_mysql_error(conn));
    bool displayed = false, oom = false;
    int status;
    do {
        MYSQL_RES *result = p_mysql_use_result(conn);
        if (!result) {
            if (p_mysql_field_count(conn)) return fail(error, capacity, p_mysql_error(conn));
            uint64_t count = p_mysql_affected_rows(conn);
            if (count <= INT64_MAX) *affected = (int64_t)count;
        } else {
            // SHOW, SELECT, and stored procedures all follow this path.
            // Display only the first result set, but drain every set.
            if (!displayed && receive) {
                displayed = true;
                int count = (int)p_mysql_num_fields(result);
                MYSQL_FIELD *info = p_mysql_fetch_fields(result);
                NDField *fields = calloc((size_t)count, sizeof(NDField));
                if (!fields) {
                    oom = true;
                } else {
                    for (int i = 0; i < count; i++) {
                        fields[i] = (NDField){info[i].name, info[i].name_length, mysql_binary(&info[i])};
                    }
                    bool more = receive(context, true, count, fields);
                    MYSQL_ROW row;
                    while (more && (row = p_mysql_fetch_row(result))) {
                        unsigned long *lengths = p_mysql_fetch_lengths(result);
                        for (int i = 0; i < count; i++) {
                            fields[i].bytes = row[i];
                            fields[i].count = lengths[i];
                        }
                        more = receive(context, false, count, fields);
                    }
                    free(fields);
                }
            }
            p_mysql_free_result(result);
            if (p_mysql_errno(conn)) return fail(error, capacity, p_mysql_error(conn));
        }
    } while ((status = p_mysql_next_result(conn)) == 0);
    if (status > 0) return fail(error, capacity, p_mysql_error(conn));
    if (oom) return fail(error, capacity, "内存不足，无法读取查询结果");
    return true;
}

static bool pg_execute(PGconn *conn, const char *sql, void *context, NDReceiver receive,
                       int64_t *affected, char *error, size_t capacity) {
    // Extended query protocol accepts exactly one statement.
    if (!p_PQsendQueryParams(conn, sql, 0, NULL, NULL, NULL, NULL, 0))
        return fail(error, capacity, p_PQerrorMessage(conn));
    bool ok = p_PQsetSingleRowMode(conn) != 0;
    if (!ok) fail(error, capacity, "PostgreSQL 单行读取初始化失败");
    bool more = ok && receive != NULL;
    NDField *fields = NULL;
    PGresult *result;
    while ((result = p_PQgetResult(conn))) {
        ExecStatusType status = p_PQresultStatus(result);
        if (status == PGRES_COMMAND_OK) {
            const char *count = p_PQcmdTuples(result);
            if (count && *count) *affected = strtoll(count, NULL, 10);
        } else if (status == PGRES_SINGLE_TUPLE || status == PGRES_TUPLES_OK) {
            int count = p_PQnfields(result);
            if (more && !fields && count > 0) {
                fields = calloc((size_t)count, sizeof(NDField));
                if (!fields) {
                    ok = more = fail(error, capacity, "内存不足，无法读取查询结果");
                } else {
                    for (int i = 0; i < count; i++) {
                        const char *name = p_PQfname(result, i);
                        fields[i] = (NDField){name, name ? strlen(name) : 0, false};
                    }
                    more = receive(context, true, count, fields);
                }
            }
            for (int row = 0; more && row < p_PQntuples(result); row++) {
                for (int i = 0; i < count; i++) {
                    if (p_PQgetisnull(result, row, i)) {
                        fields[i] = (NDField){NULL, 0, false};
                    } else {
                        const char *text = p_PQgetvalue(result, row, i);
                        size_t size = (size_t)p_PQgetlength(result, row, i);
                        // PostgreSQL bytea (OID 17) is returned as "\x…" in text mode.
                        if (p_PQftype(result, i) == 17 && size >= 2 && text[0] == '\\' && text[1] == 'x') {
                            fields[i] = (NDField){text + 2, size - 2, true};
                        } else {
                            fields[i] = (NDField){text, size, false};
                        }
                    }
                }
                more = receive(context, false, count, fields);
            }
        } else if (status == PGRES_COPY_IN || status == PGRES_COPY_OUT || status == PGRES_COPY_BOTH) {
            ok = fail(error, capacity, "暂不支持通过标准输入输出执行 COPY");
            if (status != PGRES_COPY_OUT) p_PQputCopyEnd(conn, "COPY input unsupported");
            if (status != PGRES_COPY_IN) {
                char *buffer = NULL;
                while (p_PQgetCopyData(conn, &buffer, 0) > 0) p_PQfreemem(buffer);
            }
        } else if (status != PGRES_EMPTY_QUERY && ok) {
            ok = fail(error, capacity, p_PQresultErrorMessage(result));
        }
        p_PQclear(result);
    }
    free(fields);
    if (ok && p_PQstatus(conn) != CONNECTION_OK) return fail(error, capacity, p_PQerrorMessage(conn));
    return ok;
}

NDConnection *nd_open(bool postgres, const char *host, int port, const char *user,
                      const char *password, const char *database, bool ssl, bool readOnly,
                      char *error, size_t capacity) {
    NDConnection *db = calloc(1, sizeof(NDConnection));
    if (!db) {
        fail(error, capacity, "内存不足");
        return NULL;
    }
    int64_t ignored = 0;
    if (postgres) {
        pthread_once(&pg_once, load_pg);
        if (!pg_ready) {
            fail(error, capacity, "无法加载内置 PostgreSQL 驱动，请重新安装完整的应用");
            goto bad;
        }
        char portText[16];
        snprintf(portText, sizeof(portText), "%d", port);
        const char *keys[] = {"host", "port", "user", "password", "dbname", "connect_timeout",
            "sslmode", "client_encoding", "application_name", "gssencmode", NULL};
        const char *values[] = {host, portText, user, password, *database ? database : "postgres", "7",
            ssl ? "require" : "prefer", "UTF8", "MyDBConsole Lite", "disable", NULL};
        db->pg = p_PQconnectdbParams(keys, values, 0);
        if (!db->pg || p_PQstatus(db->pg) != CONNECTION_OK) {
            fail(error, capacity, db->pg ? p_PQerrorMessage(db->pg) : "无法初始化 PostgreSQL");
            goto bad;
        }
        if (ssl && !p_PQsslInUse(db->pg)) {
            fail(error, capacity, "此连接未使用 TLS");
            goto bad;
        }
        db->cancel = p_PQgetCancel(db->pg);
        if (!pg_execute(db->pg, "SET standard_conforming_strings = on", NULL, NULL, &ignored, error, capacity) ||
            !pg_execute(db->pg, "SET bytea_output = 'hex'", NULL, NULL, &ignored, error, capacity) ||
            (readOnly && !pg_execute(db->pg, "SET default_transaction_read_only = on",
                                    NULL, NULL, &ignored, error, capacity))) goto bad;
    } else {
        pthread_once(&mysql_once, load_mysql);
        if (!mysql_ready) {
            fail(error, capacity, "无法加载内置 MySQL / MariaDB 驱动，请重新安装完整的应用");
            goto bad;
        }
        db->port = (unsigned int)port;
        db->ssl = ssl;
        db->host = strdup(host);
        db->user = strdup(user);
        db->password = strdup(password);
        if (!db->host || !db->user || !db->password) {
            fail(error, capacity, "内存不足");
            goto bad;
        }
        db->mysql = mysql_login(db, database, error, capacity);
        if (db->mysql) db->thread_id = p_mysql_thread_id(db->mysql);
        bool ok = db->mysql && (!readOnly || mysql_execute(db->mysql, "SET SESSION TRANSACTION READ ONLY",
                                                          NULL, NULL, &ignored, error, capacity));
        p_mysql_thread_end();
        if (!ok) goto bad;
    }
    return db;

bad:
    nd_close(db);
    return NULL;
}

bool nd_execute(NDConnection *db, const char *sql, void *context, NDReceiver receive,
                int64_t *affected, char *error, size_t capacity) {
    if (db->pg) return pg_execute(db->pg, sql, context, receive, affected, error, capacity);
    if (p_mysql_thread_init()) return fail(error, capacity, "MySQL 线程初始化失败");
    bool ok = mysql_execute(db->mysql, sql, context, receive, affected, error, capacity);
    p_mysql_thread_end();
    return ok;
}

void nd_interrupt(NDConnection *db) {
    char buffer[256];
    if (db->cancel) {
        p_PQcancel(db->cancel, buffer, sizeof(buffer));
    } else if (db->mysql) {
        MYSQL *other = mysql_login(db, "", buffer, sizeof(buffer));
        if (other) {
            char command[64];
            snprintf(command, sizeof(command), "KILL QUERY %lu", db->thread_id);
            p_mysql_real_query(other, command, strlen(command));
            p_mysql_close(other);
        }
        p_mysql_thread_end();
    }
}

void nd_close(NDConnection *db) {
    if (!db) return;
    if (db->cancel) p_PQfreeCancel(db->cancel);
    if (db->pg) p_PQfinish(db->pg);
    if (db->mysql) {
        p_mysql_thread_init();
        p_mysql_close(db->mysql);
        p_mysql_thread_end();
    }
    if (db->password) memset_s(db->password, strlen(db->password), 0, strlen(db->password));
    free(db->password);
    free(db->user);
    free(db->host);
    free(db);
}
