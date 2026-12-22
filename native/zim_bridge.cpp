#define ZIMBRIDGE_BUILD 1
#include "zim_bridge.h"

#include <zim/archive.h>
#include <zim/entry.h>
#include <zim/error.h>
#include <zim/item.h>
#include <zim/search.h>
#include <zim/uuid.h>
#include <zim/zim.h>

#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <exception>
#include <new>
#include <sstream>
#include <string>
#include <vector>

// vcpkg.json builds libzim with the "xapian" feature, so full-text search is always available.
// (LIBZIM_WITH_XAPIAN is defined without a value, which cannot be used in an #if on MSVC.)
#define ZB_HAS_SEARCH 1

namespace {

void set_err(char* err, int len, const std::string& msg) {
    if (!err || len <= 0) return;
    size_t n = std::min<size_t>(msg.size(), static_cast<size_t>(len) - 1);
    std::memcpy(err, msg.data(), n);
    err[n] = '\0';
}

int copy_str(const std::string& s, char* buf, int len) {
    if (buf && len > 0) {
        size_t n = std::min<size_t>(s.size(), static_cast<size_t>(len) - 1);
        std::memcpy(buf, s.data(), n);
        buf[n] = '\0';
    }
    return static_cast<int>(s.size());
}

uint8_t* dup_bytes(const char* p, size_t n) {
    uint8_t* out = static_cast<uint8_t*>(std::malloc(n ? n : 1));
    if (!out) throw std::bad_alloc();
    if (n) std::memcpy(out, p, n);
    return out;
}

inline zim::Archive* A(ZbArchive a) { return static_cast<zim::Archive*>(a); }

}  // namespace

ZB_API ZbArchive zb_open(const char* path_utf8, char* err, int err_len) {
    try {
        if (err && err_len > 0) err[0] = '\0';
        return new zim::Archive(std::string(path_utf8 ? path_utf8 : ""));
    } catch (const std::exception& e) {
        set_err(err, err_len, e.what());
    } catch (...) {
        set_err(err, err_len, "Unknown error while opening the ZIM file.");
    }
    return nullptr;
}

ZB_API void zb_close(ZbArchive archive) {
    delete A(archive);
}

ZB_API void zb_free(void* p) {
    std::free(p);
}

ZB_API int zb_uuid(ZbArchive archive, char* buf, int buf_len) {
    try {
        std::ostringstream os;
        os << A(archive)->getUuid();
        return copy_str(os.str(), buf, buf_len);
    } catch (...) {
        return -1;
    }
}

ZB_API int zb_main_title(ZbArchive archive, char* buf, int buf_len) {
    try {
        return copy_str(A(archive)->getMainEntry().getTitle(), buf, buf_len);
    } catch (...) {
        return -1;
    }
}

ZB_API uint32_t zb_article_count(ZbArchive archive) {
    try { return static_cast<uint32_t>(A(archive)->getArticleCount()); } catch (...) { return 0; }
}

ZB_API uint32_t zb_media_count(ZbArchive archive) {
    try { return static_cast<uint32_t>(A(archive)->getMediaCount()); } catch (...) { return 0; }
}

ZB_API int zb_has_fulltext_index(ZbArchive archive) {
    try { return A(archive)->hasFulltextIndex() ? 1 : 0; } catch (...) { return 0; }
}

ZB_API int zb_get_metadata(ZbArchive archive, const char* key, uint8_t** data, int64_t* size) {
    try {
        // getMetadata() throws when the key does not exist.
        std::string value = A(archive)->getMetadata(std::string(key ? key : ""));
        *data = dup_bytes(value.data(), value.size());
        *size = static_cast<int64_t>(value.size());
        return 1;
    } catch (...) {
        *data = nullptr;
        *size = 0;
        return 0;
    }
}

ZB_API int zb_get_illustration(ZbArchive archive, uint32_t size, uint8_t** data, int64_t* len) {
    try {
        zim::Item item = A(archive)->getIllustrationItem(size);
        zim::Blob blob = item.getData();
        *data = dup_bytes(blob.data(), blob.size());
        *len = static_cast<int64_t>(blob.size());
        return 1;
    } catch (...) {
        *data = nullptr;
        *len = 0;
        return 0;
    }
}

ZB_API int zb_read_item(ZbArchive archive, const char* path, int64_t offset, int64_t length,
                        char* mime, int mime_len, int64_t* total_size,
                        uint8_t** data, int64_t* data_len, char* err, int err_len) {
    *data = nullptr;
    *data_len = 0;
    if (total_size) *total_size = 0;
    if (mime && mime_len > 0) mime[0] = '\0';
    try {
        zim::Archive* ar = A(archive);
        zim::Entry entry = (path && *path) ? ar->getEntryByPath(std::string(path))
                                           : ar->getMainEntry();
        zim::Item item = entry.getItem(true);  // follow redirects

        copy_str(item.getMimetype(), mime, mime_len);

        const int64_t total = static_cast<int64_t>(item.getSize());
        if (total_size) *total_size = total;

        int64_t off = std::max<int64_t>(0, std::min<int64_t>(offset, total));
        int64_t len = (length < 0 || off + length > total) ? (total - off) : length;

        if (len == 0) {
            *data = dup_bytes("", 0);
            *data_len = 0;
            return 1;
        }

        zim::Blob blob = (off == 0 && len == total)
                             ? item.getData()
                             : item.getData(static_cast<zim::offset_type>(off),
                                            static_cast<zim::size_type>(len));
        *data = dup_bytes(blob.data(), blob.size());
        *data_len = static_cast<int64_t>(blob.size());
        return 1;
    } catch (const zim::EntryNotFound&) {
        return 0;
    } catch (const std::exception& e) {
        set_err(err, err_len, e.what());
        return -1;
    } catch (...) {
        set_err(err, err_len, "Unknown error while reading the ZIM entry.");
        return -1;
    }
}

ZB_API int zb_search(ZbArchive archive, const char* query, int max_results,
                     uint8_t** data, int64_t* len, char* err, int err_len) {
    *data = nullptr;
    *len = 0;
#if ZB_HAS_SEARCH
    try {
        zim::Searcher searcher(*A(archive));
        zim::Query q{std::string(query ? query : "")};
        zim::Search search = searcher.search(q);

        int estimated = static_cast<int>(search.getEstimatedMatches());
        int count = std::min(estimated, max_results);
        if (count <= 0) {
            *data = dup_bytes("", 0);
            return 0;
        }

        std::string packed;
        int n = 0;
        zim::SearchResultSet results = search.getResults(0, count);
        for (auto it = results.begin(); it != results.end(); ++it) {
            const std::string path = it.getPath();
            const std::string title = it.getTitle();
            packed.append(path);
            packed.push_back('\0');
            packed.append(title);
            packed.push_back('\0');
            ++n;
        }
        *data = dup_bytes(packed.data(), packed.size());
        *len = static_cast<int64_t>(packed.size());
        return n;
    } catch (const std::exception& e) {
        set_err(err, err_len, e.what());
        return -1;
    } catch (...) {
        set_err(err, err_len, "Unknown error while searching.");
        return -1;
    }
#else
    set_err(err, err_len, "This build of libzim has no full-text search support (built without Xapian).");
    return -1;
#endif
}

// A random article (HTML page), following redirects. Returns 1 with the path in `path`,
// 0 if the archive has no HTML pages, -1 on error.
ZB_API int zb_random_entry(ZbArchive archive, char* path, int path_len, char* err, int err_len) {
    try {
        for (int i = 0; i < 40; ++i) {
            zim::Entry entry = A(archive)->getRandomEntry();
            zim::Item item = entry.getItem(true);
            if (item.getMimetype().rfind("text/html", 0) == 0) {
                copy_str(item.getPath(), path, path_len);
                return 1;
            }
        }
        return 0;
    } catch (const std::exception& e) {
        set_err(err, err_len, e.what());
        return -1;
    } catch (...) {
        set_err(err, err_len, "Unknown error while picking a random article.");
        return -1;
    }
}
