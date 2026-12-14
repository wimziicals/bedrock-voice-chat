#include <windows.h>

typedef unsigned int (*InitFn)(void *);

static HINSTANCE g_self;

static DWORD WINAPI LoaderThread(LPVOID unused)
{
    (void)unused;

    WCHAR path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_self, path, MAX_PATH);

    HMODULE client = NULL;

    if (n > 0 && n < MAX_PATH)
    {
        int cut = -1;

        for (DWORD i = 0; i < n; i++)
        {
            if (path[i] == L'\\' || path[i] == L'/')
            {
                cut = (int)i;
            }
        }

        if (cut >= 0)
        {
            static const WCHAR name[] = L"BedrockVoiceChat.Client.dll";
            int j = 0;

            while (name[j] != 0 && (cut + 1 + j) < (MAX_PATH - 1))
            {
                path[cut + 1 + j] = name[j];
                j++;
            }

            path[cut + 1 + j] = 0;
            client = LoadLibraryW(path);
        }
    }

    if (client == NULL)
    {
        client = LoadLibraryW(L"BedrockVoiceChat.Client.dll");
    }

    if (client != NULL)
    {
        InitFn init = (InitFn)GetProcAddress(client, "Init");

        if (init != NULL)
        {
            init(NULL);
        }
    }

    return 0;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved)
{
    (void)reserved;

    if (reason == DLL_PROCESS_ATTACH)
    {
        g_self = inst;
        DisableThreadLibraryCalls(inst);

        HANDLE t = CreateThread(NULL, 0, LoaderThread, NULL, 0, NULL);

        if (t != NULL)
        {
            CloseHandle(t);
        }
    }

    return TRUE;
}
