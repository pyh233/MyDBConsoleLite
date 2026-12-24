#ifndef MYDB_NETWORK_H
#define MYDB_NETWORK_H
#include <stdint.h>
#include <stddef.h>
#include <stdbool.h>

typedef struct NDConnection NDConnection;
typedef struct {
    const char *bytes;
    size_t count;
    bool binary;
} NDField;

// Values are borrowed for the duration of the callback. Returning false
// stops copying rows while still consuming the server's response.
typedef bool (*NDReceiver)(void *context, bool heading, int count, const NDField *fields);
NDConnection *nd_open(bool postgres, const char *host, int port, const char *user,
                      const char *password, const char *database, bool ssl, bool readOnly,
                      char *error, size_t capacity);
bool nd_execute(NDConnection *db, const char *sql, void *context, NDReceiver receive,
                int64_t *affected, char *error, size_t capacity);
void nd_interrupt(NDConnection *db);
void nd_close(NDConnection *db);
#endif
