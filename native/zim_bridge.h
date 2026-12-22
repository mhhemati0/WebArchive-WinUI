// ZimBridge: a tiny flat-C wrapper around the C++ libzim API so that .NET can
// call it through P/Invoke. All strings are UTF-8. Every buffer returned
// through an out-pointer is allocated with malloc() and must be released with
// zb_free().
#pragma once

#include <stdint.h>

#ifdef _WIN32
#  ifdef ZIMBRIDGE_BUILD
#    define ZB_API extern "C" __declspec(dllexport)
#  else
#    define ZB_API extern "C" __declspec(dllimport)
#  endif
#else
#  define ZB_API extern "C" __attribute__((visibility("default")))
#endif

typedef void* ZbArchive;

// Opens a ZIM file. Returns NULL on failure and writes a message into `err`.
ZB_API ZbArchive zb_open(const char* path_utf8, char* err, int err_len);
ZB_API void zb_close(ZbArchive archive);
ZB_API void zb_free(void* p);

// String getters copy a NUL-terminated UTF-8 string into `buf` (truncated if
// needed) and return the full length in bytes (without the NUL), or -1 when
// the value does not exist.
ZB_API int zb_uuid(ZbArchive archive, char* buf, int buf_len);
ZB_API int zb_main_title(ZbArchive archive, char* buf, int buf_len);

ZB_API uint32_t zb_article_count(ZbArchive archive);
ZB_API uint32_t zb_media_count(ZbArchive archive);
ZB_API int zb_has_fulltext_index(ZbArchive archive);

// Returns 1 if the metadata key exists, 0 otherwise.
ZB_API int zb_get_metadata(ZbArchive archive, const char* key, uint8_t** data, int64_t* size);
// Returns 1 if an illustration of that size exists, 0 otherwise.
ZB_API int zb_get_illustration(ZbArchive archive, uint32_t size, uint8_t** data, int64_t* len);

// Reads (a slice of) the item stored at `path`, following redirects. An empty
// or NULL path selects the archive's main page.
//   offset / length : byte range; length < 0 means "to the end"
//   mime            : receives the MIME type (NUL-terminated)
//   total_size      : receives the full size of the item
// Returns 1 on success, 0 if the entry does not exist, -1 on error.
ZB_API int zb_read_item(ZbArchive archive, const char* path, int64_t offset, int64_t length,
                        char* mime, int mime_len, int64_t* total_size,
                        uint8_t** data, int64_t* data_len, char* err, int err_len);

// Full-text search (needs libzim built with Xapian). Results are packed as
// "path\0title\0path\0title\0...". Returns the number of results, or -1 on
// error (including "archive has no full-text index").
ZB_API int zb_search(ZbArchive archive, const char* query, int max_results,
                     uint8_t** data, int64_t* len, char* err, int err_len);

// A random HTML article. Returns 1 (path written to `path`), 0 (none found) or -1 (error).
ZB_API int zb_random_entry(ZbArchive archive, char* path, int path_len, char* err, int err_len);
