// Exercise the packaged IContextMenu with Windows-created CF_HDROP data.
// The "installed" mode also verifies per-user COM registration.
#include <windows.h>
#include <shlobj.h>
#include <wrl/client.h>
#include <string>
#include <vector>
#include <cstdio>
using Microsoft::WRL::ComPtr;

#define CHECK(x) do { if (!(x)) { fwprintf(stderr, L"Shell check failed at line %d\n", __LINE__); return 1; } } while (0)

int wmain(int argc, wchar_t** argv) {
    CHECK(argc >= 4 && SUCCEEDED(OleInitialize(nullptr)));
    CLSID clsid;
    CHECK(SUCCEEDED(CLSIDFromString(L"{78C8A82A-9CA7-441F-A0C1-CFDEA2F42DE6}", &clsid)));
    const bool installed = wcscmp(argv[1], L"installed") == 0;
    HMODULE dll = installed ? nullptr : LoadLibraryW(argv[1]);
    CHECK(installed || dll);
    {
        ComPtr<IShellExtInit> init;
        if (installed) {
            CHECK(SUCCEEDED(CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&init))));
        } else {
            auto create = reinterpret_cast<decltype(&DllGetClassObject)>(GetProcAddress(dll, "DllGetClassObject"));
            ComPtr<IClassFactory> factory;
            CHECK(create && SUCCEEDED(create(clsid, IID_PPV_ARGS(&factory))));
            CHECK(SUCCEEDED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&init))));
        }
        auto parentId = ILCreateFromPathW(argv[3]);
        CHECK(parentId && ILRemoveLastID(parentId));
        std::vector<PIDLIST_ABSOLUTE> owned;
        std::vector<PCUITEMID_CHILD> selection;
        for (int i = 3; i < argc; ++i) {
            auto file = ILCreateFromPathW(argv[i]);
            CHECK(file);
            owned.push_back(file);
            selection.push_back(ILFindLastID(file));
        }
        ComPtr<IDataObject> data;
        CHECK(SUCCEEDED(SHCreateDataObject(parentId, static_cast<UINT>(selection.size()), selection.data(), nullptr, IID_PPV_ARGS(&data))));
        CHECK(SUCCEEDED(init->Initialize(nullptr, data.Get(), nullptr)));
        ComPtr<IContextMenu> menu;
        CHECK(SUCCEEDED(init.As(&menu)));
        HMENU parent = CreatePopupMenu();
        CHECK(parent && menu->QueryContextMenu(parent, 0, 100, 999, CMF_DEFAULTONLY) == S_OK);
        auto count = menu->QueryContextMenu(parent, 0, 100, 999, CMF_NORMAL);
        HMENU sub = GetSubMenu(parent, 0);
        CHECK(SUCCEEDED(count) && sub && GetMenuItemCount(sub) == HRESULT_CODE(count));
        int command = -1;
        for (int i = 0; i < GetMenuItemCount(sub); ++i) {
            wchar_t name[256]{};
            GetMenuStringW(sub, i, name, 256, MF_BYPOSITION);
            if (std::wstring(name) == argv[2]) command = GetMenuItemID(sub, i) - 100;
            if (argc > 4) CHECK(std::wstring(name) != L"Открыть в Arkvello");
        }
        CHECK(command >= 0);
        CMINVOKECOMMANDINFO info{};
        info.cbSize = sizeof(info);
        info.lpVerb = MAKEINTRESOURCEA(command);
        info.nShow = SW_SHOWNORMAL;
        CHECK(SUCCEEDED(menu->InvokeCommand(&info)));
        DestroyMenu(parent);
        for (auto item : owned) CoTaskMemFree(item);
        CoTaskMemFree(parentId);
    }
    if (dll) {
        auto unload = reinterpret_cast<decltype(&DllCanUnloadNow)>(GetProcAddress(dll, "DllCanUnloadNow"));
        CHECK(unload && unload() == S_OK);
        FreeLibrary(dll);
    }
    OleUninitialize();
    return 0;
}
