#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>


// IDA MCP, ASTA SHA 1c7af17d...: callback 0x140326FA0(char*, char*).
// A Windows x64 C bridge is required because the game loads a native SDK DLL.
typedef void (*LoginCallback)(const char *, const char *);
static LoginCallback login_callback;
static UINT_PTR login_timer;
static char pending_account[33];
static char pending_payload[192];
static int auto_login_queued;
#define API __declspec(dllexport)

static void Stage(const char *stage)
{
    char root[MAX_PATH], path[MAX_PATH + 32], previous[MAX_PATH + 48];
    DWORD size = GetEnvironmentVariableA("IMPACT_LOCAL_ROOT", root, sizeof(root));
    if (!size || size >= sizeof(root)) return;
    snprintf(path, sizeof(path), "%s\\local-platform.log", root);
    WIN32_FILE_ATTRIBUTE_DATA info;
    if (GetFileAttributesExA(path, GetFileExInfoStandard, &info) && (info.nFileSizeHigh || info.nFileSizeLow > 65536))
    {
        snprintf(previous, sizeof(previous), "%s.previous", path);
        MoveFileExA(path, previous, MOVEFILE_REPLACE_EXISTING);
    }
    FILE *log = fopen(path, "a");
    if (log) { fprintf(log, "%llu thread=%lu %s\n", (unsigned long long)GetTickCount64(), GetCurrentThreadId(), stage); fclose(log); }
}

static void CancelPendingLogin(void)
{
    if (login_timer) KillTimer(NULL, login_timer);
    login_timer = 0;
    SecureZeroMemory(pending_account, sizeof(pending_account));
    SecureZeroMemory(pending_payload, sizeof(pending_payload));
}

static VOID CALLBACK DeliverLogin(HWND window, UINT message, UINT_PTR timer, DWORD time)
{
    (void)window; (void)message; (void)time;
    KillTimer(NULL, timer);
    if (timer != login_timer) return;
    login_timer = 0;
    if (!login_callback) { Stage("callback_missing"); return; }
    Stage("login_callback_begin");
    login_callback(pending_account, pending_payload);
    Stage("login_callback_delivered");
    SecureZeroMemory(pending_account, sizeof(pending_account));
    SecureZeroMemory(pending_payload, sizeof(pending_payload));
}

API void Native_SetLoginDataCB(LoginCallback callback)
{
    CancelPendingLogin();
    login_callback = callback;
    Stage(callback ? "login_callback_registered" : "login_callback_cleared");
}
API const char *Native_GetDeviceID(void) { return "asta-local-device"; }
API const char *Native_GetDeviceLang(void) { return "TW"; }
API const char *Native_LanguageTranslate(int language) { (void)language; return "TW"; }

static int QueueLogin(UINT delay)
{
    CancelPendingLogin();
    Stage("login_requested");
    char account[33], token[65], expected[MAX_PATH], current[MAX_PATH], line[256] = {0};
    DWORD length = GetEnvironmentVariableA("IMPACT_LOCAL_ACCOUNT", account, sizeof(account));
    DWORD root_length = GetEnvironmentVariableA("IMPACT_LOCAL_ROOT", expected, sizeof(expected));
    DWORD token_length = GetEnvironmentVariableA("IMPACT_LOCAL_TOKEN", token, sizeof(token));
    // Account/path may come from private settings; the one-use login ticket is
    // supplied only by the launcher and is never stored in the INI or logs.
    if (!length) length = GetPrivateProfileStringA("Local", "Account", "", account, sizeof(account), ".\\impact-local.ini");
    if (!root_length) root_length = GetPrivateProfileStringA("Local", "Runtime", "", expected, sizeof(expected), ".\\impact-local.ini");
    if (!length || length > 20 || token_length != 64 || !root_length || root_length >= sizeof(expected) ||
        !GetCurrentDirectoryA(sizeof(current), current) || _stricmp(expected, current) != 0 || !login_callback)
        { Stage("login_context_rejected"); return 0; }
    for (DWORD index = 0; index < length; index++)
        if (!((account[index] >= 'a' && account[index] <= 'z') || (account[index] >= 'A' && account[index] <= 'Z') ||
              (account[index] >= '0' && account[index] <= '9') || account[index] == '_')) { Stage("account_format_rejected"); return 0; }
    for (DWORD index = 0; index < token_length; index++)
        if (!((token[index] >= '0' && token[index] <= '9') || (token[index] >= 'A' && token[index] <= 'F') ||
              (token[index] >= 'a' && token[index] <= 'f'))) { Stage("ticket_format_rejected"); return 0; }
    FILE *configuration = fopen("connect.ini", "r");
    if (!configuration) { Stage("connection_config_missing"); return 0; }
    int has_server = fgets(line, sizeof(line), configuration) != NULL;
    fclose(configuration);
    line[strcspn(line, "\r\n")] = '\0';
    char expected_endpoint[96], expected_line[112];
    DWORD ep_length = GetEnvironmentVariableA("IMPACT_SERVER_ENDPOINT", expected_endpoint, sizeof(expected_endpoint));
    if (ep_length > 0 && ep_length < sizeof(expected_endpoint))
        snprintf(expected_line, sizeof(expected_line), "Server=%s", expected_endpoint);
    else
        snprintf(expected_line, sizeof(expected_line), "Server=127.0.0.1,6546");
    if (!has_server || strcmp(line, expected_line) != 0 || strcmp(expected_line, "Server=127.0.0.1,6546") != 0)
        { Stage("local_endpoint_rejected"); return 0; }
    memcpy(pending_account, account, length + 1);
    snprintf(pending_payload, sizeof(pending_payload),
        "{\"token\":\"%s\",\"clientip\":\"127.0.0.1\",\"default_server\":\"0\"}", token);
    // The caller clears SDK login state after Native_Login returns. Deliver on
    // its next UI message cycle, on this same thread, after that reset finishes.
    login_timer = SetTimer(NULL, 0, delay, DeliverLogin);
    SecureZeroMemory(token, sizeof(token));
    Stage(login_timer ? "login_callback_queued" : "login_timer_failed");
    return login_timer != 0;
}

API void Native_Login(void) { QueueLogin(50); }
API void Native_Init(void)
{
    CancelPendingLogin(); login_callback = NULL; auto_login_queued = 0;
    Stage("native_init");
}

// ASTA 12.0.2.91 registers this last at 0x14032796F, after Native_Init.
// Only a launcher-authenticated local session opts in. Defer until this same
// client thread pumps its messages; never call client code from a worker thread.
API void Native_SetOtherEventsCB(void *callback)
{
    (void)callback; Stage("sdk_callbacks_ready");
    char enabled[8];
    if (!auto_login_queued && GetEnvironmentVariableA("ASTA_LOCAL_AUTOLOGIN", enabled, sizeof(enabled)) == 1 && enabled[0] == '1')
    {
        if (QueueLogin(250)) { auto_login_queued = 1; Stage("asta_auto_login_queued"); }
    }
}
API uintptr_t Native_GameStart(int a1,int a2,int a3,int a4,void *a5)
{ (void)a1;(void)a2;(void)a3;(void)a4;(void)a5;Stage("native_game_start");return 0; }

// Unused local platform features have no side effects and never contact the platform.
// The export names were obtained through IDA MCP from the client's GetProcAddress strings.
#define EMPTY(name) API uintptr_t name(void) { return 0; }
EMPTY(Native_Steam_Init)
EMPTY(Native_Steam_Poll)
EMPTY(Native_SavePictureToAlbum)
EMPTY(Native_SetIAPPurchaseSuccessCB)
EMPTY(Native_SetIAPPurchaseFailCB)
EMPTY(Native_SetFirstViewFinishCB)
EMPTY(Native_SetFloatBallHideCB)
EMPTY(Native_SetAgreeViewOKCB)
EMPTY(Native_SetAgeViewQuotaCB)
EMPTY(Native_SetBatteryStateCB)
EMPTY(Native_SetGVoiceEventsCB)
EMPTY(Native_SetStorageCloudCB)
EMPTY(Native_SetNetEaseSDKCB)
EMPTY(Native_ShowEnv)
EMPTY(Native_SetEnv)
EMPTY(Native_OpenWebViewTarget)
EMPTY(Native_EventLog_ShowServerList)
EMPTY(Native_EventLog_SelectServer)
EMPTY(Native_EventLog_ClickEnterWorld)
EMPTY(Native_EventLog_GetCharacterList)
EMPTY(Native_EventLog_ClickCreateCharacter)
EMPTY(Native_EventLog_CreateCharacterSucceed)
API void Native_EventLog_EnterMainScene(void) { Stage("main_scene_entered"); }
EMPTY(Native_EventLog)
EMPTY(Native_EventLog_purchase_showlist)
EMPTY(Native_EventLog_TapToStart)
EMPTY(Native_SetLanguage)
EMPTY(Native_Recaptcha)
EMPTY(Native_ShowAIHelp)
EMPTY(Native_Steam_GetAuthSessionTicket)
EMPTY(Native_ShowAgeView)
EMPTY(Native_EventLogS)
EMPTY(Native_GameExtraData)
API void Native_FirstViewLogined(void) { Stage("first_view_logged_in"); }
