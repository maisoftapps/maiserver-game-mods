/*
 * maiServer WorldRules for RuneScape: Dragonwilds (Linux dedicated server)
 *
 * The game has about 60 world rules of its own (carry weight, keeping items on
 * death, XP, stamina, ...), but offers them only when a world is made as
 * "Custom", which characters from Normal worlds cannot join. The game itself
 * reads the rules in every world. This library adds the owner's values to the
 * list the server sends to its players, and leaves the world's difficulty alone.
 *
 *   LD_PRELOAD=./worldrules.so \
 *   MAISERVER_DW_RULES='Difficulty.Player.InventoryCarryCapacityScale=10' \
 *   ./RSDragonwildsServer-Linux-Shipping ...
 *
 * Players install nothing. Nothing is written to the save or to disk, so a
 * start without this library is a normal start.
 *
 * HOW. The server ships a symbol file naming its functions. We find
 *   USurvivalDifficultyComponent::UpdateCustomSettingsFromWorldSettings()
 * which copies the world's own rules into the replicated list and then calls
 *   USurvivalDifficultyComponent::UpdateDifficultySubsystem()
 * and point that one call at `apply` below, which adds ours first. If anything
 * is not exactly as expected, nothing is changed and the log says why.
 *
 * Finding code through the symbol file, and refusing on any mismatch, follows
 * dragonwilds-netspeed by jordanarldt (MIT). See THIRD_PARTY.md.
 *
 * BUILD  gcc -O2 -fPIC -shared -Wall -Wextra -o worldrules.so worldrules.c
 */
#define _GNU_SOURCE
#include <fcntl.h>
#include <link.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unistd.h>

#define EXE "/RSDragonwildsServer-Linux-Shipping"
#define SAY(...) dprintf(2, "[maiServer.WorldRules] " __VA_ARGS__)
#define VERSION "0.1.1"
#define GAME "RuneScape: Dragonwilds"

/* One entry of the game's list: FGameplayTag (an 8-byte FName) and its value. */
struct entry { uint32_t name[2]; float value; };
/* Unreal's TArray. */
struct list { struct entry *data; int32_t num, max; };
#define LIST_AT 0xc8 /* the list inside the component; checked against the code before use */

/* The rules this mod knows, as the game names them (after "Difficulty."). */
static const char *const known[] = {
    "AI.Beast.Damage",
    "AI.Beast.Health",
    "AI.Beast.Resistances",
    "AI.Boss.Damage",
    "AI.Boss.Health",
    "AI.Boss.Resistances",
    "AI.Construct.Damage",
    "AI.Construct.Health",
    "AI.Construct.Resistances",
    "AI.Critter.Damage",
    "AI.Critter.Health",
    "AI.Critter.Resistances",
    "AI.DisableAggressiveAI",
    "AI.Garou.Damage",
    "AI.Garou.Health",
    "AI.Garou.Resistances",
    "AI.Goblin.Damage",
    "AI.Goblin.Health",
    "AI.Goblin.Resistances",
    "AI.MiniBoss.Damage",
    "AI.MiniBoss.Health",
    "AI.MiniBoss.Resistances",
    "AI.Skeleton.Damage",
    "AI.Skeleton.Health",
    "AI.Skeleton.Resistances",
    "AI.Undead.Damage",
    "AI.Undead.Health",
    "AI.Undead.Resistances",
    "AI.Zamorak.Damage",
    "AI.Zamorak.Health",
    "AI.Zamorak.Resistances",
    "Environment.FriendlyFire",
    "Player.DamageScale",
    "Player.HealthScale",
    "Player.InventoryCarryCapacityScale",
    "Player.Invulnerable",
    "Player.KeepInventoryOnDeath",
    "Player.LifewardScale",
    "Player.MaxNumberOfGravestonesPerPlayer",
    "Player.NoBuildingStability",
    "Player.ResetLastCompletedXPLevelOnDeath",
    "Player.ResistancesScale",
    "Player.SpellCooldownScale",
    "Player.SpellCostScale",
    "Player.StaminaScale",
    "Player.TeleportationCostScale",
    "Progression.AllBuildingPiecesUnlocked",
    "Progression.AllCraftingRecipesUnlocked",
    "Progression.AllSkillsMaxed",
    "Progression.BuildingMaterialCostScale",
    "Progression.CraftingCostScale",
    "Progression.ProcessingSpeedScale",
    "Progression.XPGainScale",
    "SurvivalCore.EnduranceDrainScale",
    "SurvivalCore.HungerKills",
    "SurvivalCore.HydrationDrainScale",
    "SurvivalCore.SustenanceDrainScale",
    "SurvivalCore.ThirstKills",
    "WorldEvents.MajorWorldEventFrequencyScale",
    "WorldEvents.MinorWorldEventFrequencyScale",
};
#define N_KNOWN (int)(sizeof known / sizeof *known)
static float value[N_KNOWN];  /* what the owner asked for */
static char asked[N_KNOWN];
static int n_rules;

/* Game builds it was tested on, told apart by the size of their symbol file. */
static const uint32_t tested[] = { 12022226 /* 5.6.1-271820 */ };
static uint32_t build;

enum { F_COPY, F_APPLY, F_REALLOC, F_FNAME, N_FUNCS };
static const char *const func[N_FUNCS] = {
    "USurvivalDifficultyComponent::UpdateCustomSettingsFromWorldSettings()",
    "USurvivalDifficultyComponent::UpdateDifficultySubsystem()",
    "FMemory::Realloc(void*, unsigned long, unsigned int)",
    "FName::FName(char16_t const*, EFindName)",
};
static struct { uintptr_t at, end; } found[N_FUNCS];

/* Runs in place of UpdateDifficultySubsystem(), on the game thread, server only. */
static void apply(char *component)
{
    struct list *l = (struct list *)(component + LIST_AT);
    void *(*re)(void *, unsigned long, unsigned) = (void *)found[F_REALLOC].at;
    void (*fname)(uint32_t *, const uint16_t *, int) = (void *)found[F_FNAME].at;
    int set = 0;

    if (l->num < 0 || l->max < l->num || l->max > 4096 || (l->max && !l->data)) {
        SAY("disabled: the game's rule list is not as expected\n");
        goto done;
    }
    for (int i = 0; i < N_KNOWN; i++) {
        if (!asked[i]) continue;
        char name[96];
        uint16_t wide[96];
        uint32_t tag[2] = { 0, 0 };
        int k = 0, j;
        snprintf(name, sizeof name, "Difficulty.%s", known[i]);
        do wide[k] = (unsigned char)name[k]; while (name[k++]);
        fname(tag, wide, 0 /* FNAME_Find: never make a new name */);
        if (!tag[0]) {
            SAY("skipped %s: this game build has no such rule\n", name);
            continue;
        }
        for (j = 0; j < l->num; j++)
            if (l->data[j].name[0] == tag[0] && l->data[j].name[1] == tag[1]) break;
        if (j == l->num) {
            if (l->num == l->max) {
                int32_t max = l->max + 16;
                struct entry *d = re(l->data, (unsigned long)max * sizeof *d, 0);
                if (!d) { SAY("skipped %s: out of memory\n", name); continue; }
                l->data = d;
                l->max = max;
            }
            l->data[j].name[0] = tag[0];
            l->data[j].name[1] = tag[1];
            l->num++;
        }
        l->data[j].value = value[i];
        SAY("applied: %s = %g\n", name, (double)value[i]);
        set++;
    }
    if (set < n_rules) SAY("%d of %d rules applied\n", set, n_rules);
done:
    ((void (*)(char *))found[F_APPLY].at)(component);
}

/* "Name=number;Name=number". An entry it cannot use is skipped, and said. */
static void read_rules(const char *s)
{
    while (*s) {
        size_t len = strcspn(s, ";"), name = strcspn(s, "=;");
        size_t vl = name < len ? len - name - 1 : 0;
        const char *v = s + name + 1;
        char num[16], *end = num;
        float f = 0;
        int k = N_KNOWN;
        if (vl && vl < sizeof num && strspn(v, "0123456789.") >= vl) {
            memcpy(num, v, vl);
            num[vl] = 0;
            f = strtof(num, &end);
        }
        if (end != num && !*end && f >= 0 && f <= 1e6f && !strncmp(s, "Difficulty.", 11))
            for (k = 0; k < N_KNOWN; k++)
                if (strlen(known[k]) == name - 11 && !memcmp(known[k], s + 11, name - 11)) break;
        if (k < N_KNOWN) {
            n_rules += !asked[k];
            asked[k] = 1;
            value[k] = f; /* the last one wins */
        } else if (len) SAY("skipped an entry: it takes a rule from the README and a number from 0 to 1000000\n");
        s += len + (s[len] == ';');
    }
}

/*
 * The symbol file: a u32 count, then 20-byte records sorted by address (u64
 * address from the image base, u32 line, u32 file, u32 offset of the name),
 * then the names, one per line.
 */
static const char *find_functions(const char *path, uintptr_t base)
{
    struct stat st;
    const unsigned char *p;
    uint32_t n, want[N_FUNCS];
    int fd = open(path, O_RDONLY | O_CLOEXEC), left = N_FUNCS;
    const char *err = 0;
    if (fd < 0) return "no symbol file beside the server";
    if (fstat(fd, &st) || st.st_size < 64) { close(fd); return "unreadable symbol file"; }
    size_t size = (size_t)st.st_size;
    p = mmap(0, size, PROT_READ, MAP_PRIVATE, fd, 0);
    close(fd);
    if (p == MAP_FAILED) return "unreadable symbol file";
    madvise((void *)p, size, MADV_SEQUENTIAL);
    memcpy(&n, p, 4);
    build = n;
    size_t names = 4 + (size_t)n * 20;
    if (n < 2 || names >= size) { err = "symbol file in another format"; goto out; }

    for (int f = 0; f < N_FUNCS; f++) {
        size_t len = strlen(func[f]);
        const unsigned char *q = p + names;
        for (;; q += len) {
            q = memmem(q, size - (size_t)(q - p), func[f], len);
            if (!q) { err = "a function it needs is gone"; goto out; }
            if ((q == p + names || q[-1] == '\n') && q + len < p + size && q[len] == '\n') break;
        }
        want[f] = (uint32_t)(q - p - names);
    }
    int open_f = -1;
    for (uint32_t i = 0; i < n; i++) {
        const unsigned char *r = p + 4 + (size_t)i * 20;
        uint32_t name;
        uint64_t addr;
        memcpy(&name, r + 16, 4);
        if (open_f >= 0) {
            if (name == want[open_f]) continue;
            memcpy(&addr, r, 8);
            found[open_f].end = base + addr;
            open_f = -1;
            if (!left) break;
        }
        for (int f = 0; f < N_FUNCS; f++)
            if (name == want[f] && !found[f].at) {
                memcpy(&addr, r, 8);
                found[f].at = base + addr;
                open_f = f;
                left--;
            }
    }
    if (left || open_f >= 0) err = "a function it needs has no address";
out:
    munmap((void *)p, size);
    return err;
}

struct image { uintptr_t lo, code, code_end; };

static int first_image(struct dl_phdr_info *in, size_t size, void *arg)
{
    struct image *im = arg;
    (void)size;
    im->lo = UINTPTR_MAX;
    for (int i = 0; i < in->dlpi_phnum; i++) {
        const ElfW(Phdr) *h = &in->dlpi_phdr[i];
        if (h->p_type != PT_LOAD) continue;
        uintptr_t a = in->dlpi_addr + h->p_vaddr;
        if (a < im->lo) im->lo = a;
        if ((h->p_flags & PF_X) && (h->p_flags & PF_R) && h->p_filesz > im->code_end - im->code) {
            im->code = a;
            im->code_end = a + h->p_filesz;
        }
    }
    return 1; /* the first entry is the program itself */
}

static const char *install(const char *sym)
{
    struct image im = { 0 };
    dl_iterate_phdr(first_image, &im);
    const char *err = find_functions(sym, im.lo);
    if (err) return err;
    for (int f = 0; f < N_FUNCS; f++)
        if (found[f].at < im.code || found[f].end > im.code_end || found[f].end <= found[f].at || found[f].end - found[f].at > 8192)
            return "a function it needs is not where it should be";

    /* These two are only called, so nothing below ties them to the symbol file.
     * Their opening bytes must match, or the file belongs to another build. */
    static const unsigned char realloc_is[] = { 0x55, 0x41, 0x56, 0x53, 0x89, 0xd1, 0x48, 0x89, 0xf2, 0x48, 0x89, 0xfb, 0x48, 0x8b, 0x3d };
    static const unsigned char fname_is[] = { 0x53, 0x48, 0x89, 0xf0, 0x48, 0x89, 0xfb, 0x48, 0x85, 0xf6, 0x74, 0x38, 0x0f, 0xb7, 0x38, 0x31, 0xc9, 0x48, 0x89, 0xc6, 0x66, 0x85, 0xff };
    if (found[F_REALLOC].end - found[F_REALLOC].at < sizeof realloc_is || memcmp((void *)found[F_REALLOC].at, realloc_is, sizeof realloc_is) ||
        found[F_FNAME].end - found[F_FNAME].at < sizeof fname_is || memcmp((void *)found[F_FNAME].at, fname_is, sizeof fname_is))
        return "a function it calls has changed, or the symbol file is from another build";

    /* The list must still be at LIST_AT with 12-byte entries:
     *   movsxd rax,[r13+0xd0]; test rax,rax; je ..; mov r15,[r13+0xc8]   and   add r15,12 */
    static const unsigned char num[] = { 0x49, 0x63, 0x85, LIST_AT + 8, 0, 0, 0, 0x48, 0x85, 0xc0, 0x0f, 0x84 };
    static const unsigned char dat[] = { 0x4d, 0x8b, 0xbd, LIST_AT, 0, 0, 0 };
    static const unsigned char step[] = { 0x49, 0x83, 0xc7, sizeof(struct entry) };
    const unsigned char *a = (void *)found[F_APPLY].at;
    size_t alen = found[F_APPLY].end - found[F_APPLY].at;
    const unsigned char *m = memmem(a, alen, num, sizeof num);
    if (!m || (size_t)(m - a) + sizeof num + 4 + sizeof dat > alen || memcmp(m + sizeof num + 4, dat, sizeof dat) || !memmem(a, alen, step, sizeof step))
        return "the game's rule list has changed";

    /* The one call to patch: e8 rel32, preceded by mov rdi,rbx (the component). */
    unsigned char *call = 0;
    for (unsigned char *c = (void *)(found[F_COPY].at + 3); c + 5 <= (unsigned char *)found[F_COPY].end; c++) {
        int32_t rel;
        if (*c != 0xe8 || c[-3] != 0x48 || c[-2] != 0x89 || c[-1] != 0xdf) continue;
        memcpy(&rel, c + 1, 4);
        if ((uintptr_t)(c + 5) + (intptr_t)rel != found[F_APPLY].at) continue;
        if (call) return "more than one place to change";
        call = c;
    }
    if (!call) return "the place to change is gone";

    /* A call reaches 2 GB, and this library is further away: go through a stub. */
    unsigned char *stub = MAP_FAILED;
    for (uintptr_t at = (im.code_end + 0x40000000ul) & ~0xfffful, i = 0; i < 64 && stub == MAP_FAILED; i++, at += 0x100000)
        stub = mmap((void *)at, 4096, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0);
    if (stub == MAP_FAILED) return "no memory near the game's code";
    intptr_t rel = (intptr_t)stub - (intptr_t)(call + 5);
    if (rel != (int32_t)rel) { munmap(stub, 4096); return "no memory near the game's code"; }
    void (*to)(char *) = apply;
    memcpy(stub, "\x48\xb8", 2);        /* mov rax, apply */
    memcpy(stub + 2, &to, 8);
    memcpy(stub + 10, "\xff\xe0", 2);   /* jmp rax */
    if (mprotect(stub, 4096, PROT_READ | PROT_EXEC)) return "not allowed to add code";

    int32_t r32 = (int32_t)rel;
    uintptr_t page = (uintptr_t)sysconf(_SC_PAGESIZE), from = (uintptr_t)call & ~(page - 1);
    uintptr_t to_end = ((uintptr_t)call + 5 + page - 1) & ~(page - 1);
    /* Ask for write AND execute at once: a system that forbids this says so before
     * anything is changed, and the page never stops being runnable. */
    if (mprotect((void *)from, to_end - from, PROT_READ | PROT_WRITE | PROT_EXEC)) return "not allowed to change code";
    memcpy(call + 1, &r32, 4);
    if (mprotect((void *)from, to_end - from, PROT_READ | PROT_EXEC)) SAY("note: one page of code stayed writable\n");
    __builtin___clear_cache((char *)call, (char *)call + 5);
    return 0;
}

__attribute__((constructor)) static void start(void)
{
    char path[4096 + 8];
    ssize_t len = readlink("/proc/self/exe", path, 4095);
    ssize_t want = sizeof EXE - 1;
    if (len < want || memcmp(path + len - want, EXE, (size_t)want)) return; /* not the game: a shell, awk, ... */
    const char *s = getenv("MAISERVER_DW_RULES");
    if (s) read_rules(s);
    if (!n_rules) return; /* changes nothing until asked */
    memcpy(path + len, ".sym", 5);
    const char *err = install(path);
    if (err) { SAY("disabled: %s\n", err); return; }
    SAY("ready " VERSION " on " GAME " %u\n", build);
    for (size_t i = 0; i < sizeof tested / sizeof *tested; i++) if (tested[i] == build) return;
    SAY("untested build %u: running, report issues at https://maiserver.com\n", build);
}
