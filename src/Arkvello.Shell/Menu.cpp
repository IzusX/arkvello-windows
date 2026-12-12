// Classic Explorer menu. Only collect the selection and start our sibling EXE.
// No WinUI, codec loading, disk enumeration or archive processing in Explorer.
#include <windows.h>
#include <shlobj.h>
#include <atomic>
#include <new>
#include <string>
#include <vector>

namespace {
const CLSID menuId = {0x78c8a82a, 0x9ca7, 0x441f, {0xa0,0xc1,0xcf,0xde,0xa2,0xf4,0x2d,0xe6}};
HMODULE module;
std::atomic<long> live{0};
struct Verb { PCWSTR id, label; bool filesOnly, single; };
constexpr Verb verbs[] = {
    {L"open", L"Открыть в Arkvello", false, true},
    {L"extract", L"Извлечь…", true, false},
    {L"here", L"Извлечь здесь", true, false},
    {L"to", L"Извлечь в отдельные папки", true, false},
    {L"test", L"Проверить архив", true, false},
    {L"add", L"Добавить в архив…", false, false},
    {L"7z", L"Сжать в 7z", false, false},
    {L"zip", L"Сжать в ZIP", false, false},
    {L"hash", L"Контрольные суммы", false, false},
    {L"checksum", L"Создать файл SHA-256", false, false},
    {L"verify", L"Проверить файл контрольных сумм", true, true}
};

HRESULT Launch(PCWSTR verb, const std::vector<std::wstring>& paths) {
    std::wstring exe(32768, 0);
    DWORD length = GetModuleFileNameW(module, exe.data(), static_cast<DWORD>(exe.size()));
    if (!length || length >= exe.size()) return E_FAIL;
    exe.resize(length);
    exe.resize(exe.find_last_of(L'\\') + 1);
    auto folder = exe;
    exe += L"Arkvello.exe";
    std::wstring args = L"\"" + exe + L"\" ";
    if (wcscmp(verb, L"open") == 0) args += L"--open";
    else { args += L"--shell "; args += verb; }
    for (const auto& path : paths) {
        if (path.empty() || path.find(L'"') != std::wstring::npos) return E_INVALIDARG;
        args += L" \"";
        args += path;
        if (path.back() == L'\\') args += L'\\';
        args += L'"';
        if (args.size() >= 32767) return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
    }
    STARTUPINFOW startup{sizeof(STARTUPINFOW)};
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(exe.c_str(), args.data(), nullptr, nullptr, FALSE, 0, nullptr,
                        folder.c_str(), &startup, &process)) return HRESULT_FROM_WIN32(GetLastError());
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return S_OK;
}

class Menu final : public IShellExtInit, public IContextMenu {
    std::atomic<ULONG> refs{1};
    std::vector<std::wstring> paths;
    std::vector<const Verb*> choices;
    bool folders = false;
public:
    Menu() { ++live; }
    ~Menu() { --live; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == IID_IUnknown || id == IID_IShellExtInit) *out = static_cast<IShellExtInit*>(this);
        else if (id == IID_IContextMenu) *out = static_cast<IContextMenu*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG remaining = --refs;
        if (!remaining) delete this;
        return remaining;
    }
    HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE, IDataObject* data, HKEY) override {
        paths.clear();
        choices.clear();
        folders = false;
        if (!data) return E_INVALIDARG;
        FORMATETC fmt{CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL};
        STGMEDIUM storage{};
        HRESULT hr = data->GetData(&fmt, &storage);
        if (FAILED(hr)) return hr;
        try {
            auto drop = reinterpret_cast<HDROP>(storage.hGlobal);
            UINT count = DragQueryFileW(drop, 0xffffffff, nullptr, 0);
            size_t total = 0;
            for (UINT i = 0; i < count; ++i) {
                UINT size = DragQueryFileW(drop, i, nullptr, 0);
                total += size + 3ull;
                if (!size || total >= 32767) { hr = HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE); break; }
                std::wstring path(size + 1ull, 0);
                if (DragQueryFileW(drop, i, path.data(), size + 1) != size) { hr = E_FAIL; break; }
                path.resize(size);
                paths.push_back(std::move(path));
            }
            // Shell attributes may already be cached. Avoid synchronously probing network files.
            SFGAOF attributes = SFGAO_FOLDER | SFGAO_STREAM;
            if (SUCCEEDED(SHGetAttributesFromDataObject(data, attributes, &attributes, nullptr)))
                folders = (attributes & SFGAO_FOLDER) && !(attributes & SFGAO_STREAM);
        } catch (...) { hr = E_OUTOFMEMORY; }
        ReleaseStgMedium(&storage);
        if (FAILED(hr)) paths.clear();
        return paths.empty() ? E_FAIL : S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryContextMenu(HMENU parent, UINT pos, UINT first, UINT last, UINT flags) override {
        choices.clear();
        if ((flags & CMF_DEFAULTONLY) || paths.empty() || last < first) return S_OK;
        HMENU menu = CreatePopupMenu();
        if (!menu) return E_FAIL;
        try {
            for (const auto& verb : verbs) {
                if ((verb.single && paths.size() != 1) || (verb.filesOnly && folders)) continue;
                if (choices.size() > last - first) break;
                if (!AppendMenuW(menu, MF_STRING, first + choices.size(), verb.label)) { DestroyMenu(menu); return E_FAIL; }
                choices.push_back(&verb);
            }
        } catch (...) { DestroyMenu(menu); return E_OUTOFMEMORY; }
        if (!InsertMenuW(parent, pos, MF_BYPOSITION | MF_POPUP, reinterpret_cast<UINT_PTR>(menu), L"Arkvello")) {
            DestroyMenu(menu);
            return E_FAIL;
        }
        return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, static_cast<USHORT>(choices.size()));
    }
    HRESULT STDMETHODCALLTYPE InvokeCommand(CMINVOKECOMMANDINFO* info) override {
        if (!info || !IS_INTRESOURCE(info->lpVerb)) return E_INVALIDARG;
        size_t index = LOWORD(reinterpret_cast<UINT_PTR>(info->lpVerb));
        if (index >= choices.size()) return E_INVALIDARG;
        try { return Launch(choices[index]->id, paths); } catch (...) { return E_OUTOFMEMORY; }
    }
    HRESULT STDMETHODCALLTYPE GetCommandString(UINT_PTR, UINT, UINT*, LPSTR, UINT) override { return E_NOTIMPL; }
};

class Factory final : public IClassFactory {
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id != IID_IUnknown && id != IID_IClassFactory) return E_NOINTERFACE;
        *out = this;
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { ++live; return 2; }
    ULONG STDMETHODCALLTYPE Release() override { --live; return 1; }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID id, void** out) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        Menu* menu = new(std::nothrow) Menu;
        if (!menu) return E_OUTOFMEMORY;
        HRESULT hr = menu->QueryInterface(id, out);
        menu->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override { live += lock ? 1 : -1; return S_OK; }
};
Factory factory;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) module = instance;
    return TRUE;
}
STDAPI DllCanUnloadNow() { return live == 0 ? S_OK : S_FALSE; }
STDAPI DllGetClassObject(REFCLSID id, REFIID iid, void** out) {
    if (id != menuId) return CLASS_E_CLASSNOTAVAILABLE;
    return factory.QueryInterface(iid, out);
}
