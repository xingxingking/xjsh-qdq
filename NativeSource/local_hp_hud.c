// Included by local_platform.c. Impact .58 only; no actor/HP writes or code hooks.
// MCP evidence: docs/history/research/impact/hp-hud-login-ghost-20261018.md.
#include <bcrypt.h>
#include <math.h>

static UINT_PTR hp_hud_timer;
static unsigned hp_hud_attempts;
static uintptr_t hp_hud_base;
static uintptr_t hp_hud_previous;
static uint32_t hp_hud_previous_hp, hp_hud_previous_max;

static int HudReadable(uintptr_t p, size_t length)
{
    MEMORY_BASIC_INFORMATION region;
    if (!p || !VirtualQuery((void *)p, &region, sizeof(region)) || region.State != MEM_COMMIT
        || (region.Protect & (PAGE_GUARD | PAGE_NOACCESS))
        || !(region.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY
            | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) return 0;
    return p >= (uintptr_t)region.BaseAddress && length <= region.RegionSize
        && p - (uintptr_t)region.BaseAddress <= region.RegionSize - length;
}

static int HudRead(uintptr_t p, void *value, size_t length)
{
    if (!HudReadable(p, length)) return 0;
    memcpy(value, (const void *)p, length);
    return 1;
}

static uintptr_t HudPointer(uintptr_t p)
{
    uintptr_t value = 0;
    HudRead(p, &value, sizeof(value));
    return value;
}

static void HudLog(const char *message)
{
    FILE *log = fopen("local-platform.log", "a");
    if (log) { fprintf(log, "HP HUD initialization: %s\n", message); fclose(log); }
}

static int HudPinnedImage(void)
{
    static const unsigned char expected[32] = {
        0x21,0xb3,0x11,0x44,0x8c,0xd9,0xda,0xa3,0x1a,0xc7,0xdc,0xcf,0x3c,0x31,0x44,0x6b,
        0x05,0x37,0x09,0xea,0x0b,0x17,0x8e,0x52,0x3f,0x02,0xd5,0x68,0x08,0x08,0x97,0xd2
    };
    char root[MAX_PATH], current[MAX_PATH], image[MAX_PATH], expected_path[MAX_PATH];
    WCHAR path[MAX_PATH];
    DWORD n = GetEnvironmentVariableA("IMPACT_LOCAL_ROOT", root, sizeof(root));
    if (!n || n >= sizeof(root) || !GetCurrentDirectoryA(sizeof(current), current)
        || _stricmp(root, current) || !strstr(root, "\\work\\runtime\\client-local-")) return 0;
    n = GetModuleFileNameA(NULL, image, sizeof(image));
    if (!n || n >= sizeof(image)
        || snprintf(expected_path, sizeof(expected_path), "%s\\game.bin", root) >= (int)sizeof(expected_path)
        || _stricmp(image, expected_path)) return 0;
    n = GetModuleFileNameW(NULL, path, MAX_PATH);
    if (!n || n >= MAX_PATH) return 0;
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return 0;
    BCRYPT_ALG_HANDLE algorithm = NULL;
    BCRYPT_HASH_HANDLE hash = NULL;
    unsigned char digest[32], buffer[65536];
    DWORD bytes = 0;
    int ok = 0;
    if (BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, NULL, 0) < 0
        || BCryptCreateHash(algorithm, &hash, NULL, 0, NULL, 0, 0) < 0) goto done;
    for (;;) {
        if (!ReadFile(file, buffer, sizeof(buffer), &bytes, NULL)) goto done;
        if (!bytes) break;
        if (BCryptHashData(hash, buffer, bytes, 0) < 0) goto done;
    }
    if (BCryptFinishHash(hash, digest, sizeof(digest), 0) >= 0)
        ok = memcmp(digest, expected, sizeof(expected)) == 0;
done:
    if (hash) BCryptDestroyHash(hash);
    if (algorithm) BCryptCloseAlgorithmProvider(algorithm, 0);
    CloseHandle(file);
    return ok;
}

static uintptr_t HudFindWindow(void)
{
    uintptr_t head = HudPointer(hp_hud_base + 0x1f4ed88), node = HudPointer(head);
    for (unsigned count = 0; head && node && node != head && count < 3000; ++count) {
        if (!HudReadable(node, 56)) return 0;
        size_t length = 0, capacity = 0;
        HudRead(node + 32, &length, sizeof(length));
        HudRead(node + 40, &capacity, sizeof(capacity));
        uintptr_t text = capacity > 15 ? HudPointer(node + 16) : node + 16;
        if (length == 17 && HudReadable(text, length)
            && !memcmp((void *)text, "MiniInfoCharacter", length)) {
            uintptr_t hud = HudPointer(node + 48);
            return HudPointer(hud) == hp_hud_base + 0x14d8fa0 ? hud : 0;
        }
        node = HudPointer(node);
    }
    return 0;
}

static uintptr_t HudProgressState(uintptr_t controller, int key)
{
    uintptr_t head = HudPointer(controller), node = HudPointer(head + 8);
    for (unsigned count = 0; node && node != head && count < 16; ++count) {
        unsigned char nil = 1;
        int found = -1;
        if (!HudRead(node + 25, &nil, 1) || nil || !HudRead(node + 32, &found, 4)) return 0;
        if (found == key) return HudPointer(node + 40);
        node = HudPointer(node + (key < found ? 0 : 16));
    }
    return 0;
}

static void HudCancelTimer(void)
{
    if (hp_hud_timer) KillTimer(NULL, hp_hud_timer);
    hp_hud_timer = 0;
}

static VOID CALLBACK HudInitialize(HWND window, UINT message, UINT_PTR timer, DWORD time)
{
    (void)window; (void)message; (void)time;
    if (timer != hp_hud_timer) return;
    if (++hp_hud_attempts > 600) { HudCancelTimer(); HudLog("UI not ready within 60s; skipped"); return; }
    uintptr_t hud = HudFindWindow();
    if (!hud) return;
    // Read the native source values only, on the same UI thread as MigrationDone.
    typedef uintptr_t (*WorldGetter)(void);
    typedef uintptr_t (*ActorGetter)(uintptr_t);
    uintptr_t world = ((WorldGetter)(hp_hud_base + 0x2ff8b0))();
    if (!world) return;
    uintptr_t actor = ((ActorGetter)(hp_hud_base + 0x3e1ce0))(world);
    uintptr_t data = HudPointer(actor + 24);
    uint32_t hp = 0, maximum = 0;
    if (!HudRead(data + 8, &hp, 4) || !HudRead(data + 32, &maximum, 4)
        || !maximum || hp > maximum) return;
    if (hp_hud_previous != hud) {
        hp_hud_previous = hud; hp_hud_previous_hp = hp; hp_hud_previous_max = maximum;
        return; // Wait one message-loop turn for the initial HP/UI projection.
    }
    if (hp != hp_hud_previous_hp || maximum != hp_hud_previous_max) {
        HudCancelTimer(); HudLog("health changed before initialization; native animation retained"); return;
    }
    typedef unsigned char (*VisibleGetter)(uintptr_t);
    typedef void (*ResetProgress)(uintptr_t);
    typedef void (*SetAlpha)(uintptr_t, float);
    for (unsigned offset = 288; offset <= 320; offset += 16) {
        uintptr_t controller = HudPointer(hud + offset);
        uintptr_t body = HudProgressState(controller, 0);
        uintptr_t lost = HudProgressState(controller, 2), image = HudProgressState(controller, 3);
        if (!HudReadable(body, 956) || !HudReadable(lost, 956) || !HudReadable(image, 956)) continue;
        if (!((VisibleGetter)(hp_hud_base + 0xf55b00))(body)) continue;
        float progress = 0, lost_progress = 0, image_progress = 0, lost_alpha = 0, image_alpha = 0;
        float start = 0, fade = 0;
        HudRead(body + 952, &progress, 4); HudRead(lost + 952, &lost_progress, 4);
        HudRead(image + 952, &image_progress, 4); HudRead(image + 328, &image_alpha, 4);
        HudRead(lost + 328, &lost_alpha, 4);
        HudRead(controller + 16, &start, 4); HudRead(controller + 20, &fade, 4);
        if (!isfinite(progress) || fabsf(progress - (float)hp / maximum) > 0.000001f) return;
        HudCancelTimer();
        // Only the exact idle bootstrap state. Never clear a real damage/fade transition.
        if (start != 0 || fade != 0 || lost_progress != 1.0f || image_progress != 1.0f
            || lost_alpha != 0.5f || image_alpha != 0.5f) {
            HudLog("no untouched bootstrap layers; native animation retained"); return;
        }
        ((ResetProgress)(hp_hud_base + 0xccf830))(controller);
        ((SetAlpha)(hp_hud_base + 0xf593c0))(image, 0.0f);
        HudLog("lost layers aligned to current progress; actor HP untouched");
        return;
    }
}

static void HudScheduleInitialization(void)
{
    HudCancelTimer();
    // Cache the sample gate, not window/actor pointers: those are rediscovered after login.
    static int sample_checked, sample_valid;
    if (!sample_checked) { sample_valid = HudPinnedImage(); sample_checked = 1; }
    if (!sample_valid) { HudLog("runtime root or sample hash mismatch; skipped"); return; }
    hp_hud_base = (uintptr_t)GetModuleHandleW(NULL);
    hp_hud_attempts = 0; hp_hud_previous = 0;
    hp_hud_timer = SetTimer(NULL, 0, 100, HudInitialize);
    if (!hp_hud_timer) HudLog("UI timer could not be installed; skipped");
}
