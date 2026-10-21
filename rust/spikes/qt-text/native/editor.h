#pragma once
#include <cstddef>
using MoxzkEditorCallback = int (*)(void *, const char *, size_t);
extern "C" {
__declspec(dllexport) int moxzk_editor_run(const char *, size_t, const unsigned char *, size_t,
    MoxzkEditorCallback, void *, int) noexcept;
__declspec(dllexport) int moxzk_editor_update(const char *, size_t, const unsigned char *, size_t) noexcept;
__declspec(dllexport) void moxzk_editor_status(const char *, size_t) noexcept;
__declspec(dllexport) int moxzk_editor_models(const char *, size_t) noexcept;
__declspec(dllexport) int moxzk_editor_search(const char *, size_t) noexcept;
__declspec(dllexport) int moxzk_editor_uuid(char *, size_t) noexcept;
__declspec(dllexport) int moxzk_editor_renderable(const char *, size_t) noexcept;
__declspec(dllexport) int moxzk_editor_export_progress(size_t, size_t) noexcept;
}

