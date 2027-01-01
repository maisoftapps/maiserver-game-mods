/*
 * maiServer WorldRules for RuneScape: Dragonwilds (Linux dedicated server)
 *
 * The game has about 70 world rules of its own (carry weight, keeping items on
 * death, XP, stamina, ...), but offers them only when a world is made as
 * "Custom", which characters from Normal worlds cannot join. The game itself
 * reads the rules in every world. This library adds the owner's values to the
 * list the server sends to its players, and leaves the world's difficulty alone.
 *
 *   LD_PRELOAD=./worldrules.so \
 *   MAISERVER_DW_RULES_FILE=WorldRules.ini \
 *   ./RSDragonwildsServer-Linux-Shipping ...
 *
 * The file holds one rule per line, "Difficulty.Player.InventoryCarryCapacityScale=10".
 * Saving it changes the running world within seconds. Players install nothing.
 * Nothing is written to the save, so a start without this library is a normal start, but for a
 * potion somebody drank while BUFFS below was on.
 *
 * COUNT. MAISERVER_DW_STATUS_FILE=WorldRules.status.json names a file that says how many
 * players are connected, {"players":2}, by the game's own count. It is there only while
 * a world runs and the count is known: no file means unknown, never nobody. Without the
 * variable there is no such file.
 *
 * HOW. The server ships a symbol file naming its functions. We find
 *   USurvivalDifficultyComponent::UpdateCustomSettingsFromWorldSettings()
 * which copies the world's own rules into the replicated list and then calls
 *   USurvivalDifficultyComponent::UpdateDifficultySubsystem()
 * and point that one call at `apply` below, which adds ours first. If anything
 * is not exactly as expected, nothing is changed and the log says why.
 *
 * LIVE. The game sends the list to a player once, as they join. We register it as
 * sent whenever it changes instead (one byte in GetLifetimeReplicatedProps); the
 * player's own game already handles its arrival. One call in the main loop goes
 * through `tick`, which looks at the file each second and, when it changed, runs
 * the game's copy function again: that empties the list and refills it. If a game
 * update moves any of this, only the live part is off: rules apply at the next start.
 *
 * A player's screen shows the carry limit as it was when their load last changed. So
 * after a change we add 0.0137 to each player's recorded load and take it off again a
 * second later: their game redraws both times. See `redraw`.
 *
 * MENUS. A player's build and recipe menus ask for the two "all unlocked" rules only when
 * something is unlocked. So two seconds after one of these changed we send each player the
 * game's own message for that, with nothing in it. Building as a whole has a lock of its own,
 * which the game opens for that rule only as a player joins: we open it then too. See `refresh`.
 *
 * REACH. "maiServer.BuildingReachScale=2" is a rule of ours. A building piece gets the strength
 * of the piece it hangs on, less a loss for the distance, and falls below a minimum. The
 * two places that do this for what stands multiply that loss by `reach_loss` too, 1 / reach.
 * The check of a new piece starts from the strengths the server sent, in the player's own game
 * as well, so it needs nothing.
 * Buildings made this way fall without it, for good. So only a number or "default" in the file
 * lowers the reach, never a line that is wrong or gone while the world runs. And where we do
 * not know the reach, or cannot give it because a game update moved this code, the game's
 * strengths are frozen as they were saved. See `install_reach` and `freeze`.
 *
 * BUFFS. "Buffs.FoodDurationScale=2" is ours too. How long the buff of a food, drink or potion lasts
 * comes from one function of the game, which goes through `buff_length`. What is already running
 * keeps its time until the player joins again: the game then cuts the time left of food and drink
 * to the length of that moment, and leaves a potion's as it was saved. So while a file cannot be
 * read, somebody who joins can lose extra time of a food, and nothing else.
 *
 * SPELLS. "Buffs.SpellDurationScale=2" does that for the spells named in `spell`, and for nothing
 * else: poison, cooldowns, prayers and what enemies do go through the same code. They end in three
 * ways, and each has a switch of its own. An effect with a length gets it as it is added. The
 * Tempest Shield and the Fire Spirit run on a timer in game hours, which gets longer, and their
 * start moves with it, because each player's game counts the normal length from there: they look
 * new until the last stretch. A weapon enchant has a time limit. What runs already keeps its time.
 *
 * PLAYERS. MAISERVER_DW_PLAYERS_DIR=.maiserver-players names a folder for a control panel: who is
 * on and who is banned in `status`, orders in `requests`, answers in `results`. It uses what the
 * game keeps for its own admin screen, so a ban is the game's ban, in its own file. See `players`.
 *
 * Finding code through the symbol file, and refusing on any mismatch, follows
 * dragonwilds-netspeed by jordanarldt (MIT). See THIRD_PARTY.md.
 *
 * BUILD  gcc -O2 -fPIC -shared -Wall -Wextra -o worldrules.so worldrules.c
 */
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <link.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <sys/uio.h>
#include <time.h>
#include <unistd.h>

#define EXE "/RSDragonwildsServer-Linux-Shipping"
#define SAY(...) dprintf(2, "[maiServer.WorldRules] " __VA_ARGS__)
#define VERSION "0.9.0"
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
    "AI.Global",
    "AI.Goblin.Damage",
    "AI.Goblin.Health",
    "AI.Goblin.Resistances",
    "AI.Kalphite.Damage",
    "AI.Kalphite.Health",
    "AI.Kalphite.Resistances",
    "AI.Kothaar.Damage",
    "AI.Kothaar.Health",
    "AI.Kothaar.Resistances",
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

#define REACH "maiServer.BuildingReachScale"
static float reach = 1; /* how many times further a building carries; 1 is the game's own */
static int reach_line;  /* what we read of it: 1 a number or "default", -1 a line we cannot use, 0 nothing */
static int reach_unknown; /* the file could not be read at the start, or its line not used */

/* Not "maiServer.": versions before 0.8.0 take any such line they do not know for a broken reach. */
#define BUFFS "Buffs.FoodDurationScale"
static float buffs = 1; /* how many times longer food, drink and potion buffs last */

#define SPELLS "Buffs.SpellDurationScale"
static float spells = 1; /* how many times longer the spells in `spell` last */

/* Game builds it was tested on, told apart by the size of their symbol file. */
static const uint32_t tested[] = { 12022226 /* 5.6.1-271820 */ };
static uint32_t build;

/* From F_PROPS on they are for changing rules live only; then three for the
 * players' screens, one for the count, four for their menus, five for the reach,
 * the players', one for the buffs, and thirteen for the spells. */
enum { F_COPY, F_APPLY, F_REALLOC, F_FNAME, N_NEEDED, F_PROPS = N_NEEDED, F_TICK, F_DEFER, F_BEGIN, F_BASE_BEGIN, F_WEIGH, F_COUNT, F_PROGRESS, F_BUILDINGS, F_RECIPES, F_BUILD_MODE, F_SPREAD, F_SINGLE, F_STABILITY, F_STABILITY_TICK, F_UPDATE,
       F_GAME, F_SUBSYSTEM, F_MATCHER, F_LOGIN, F_BANNED, F_BY_NAME, F_KICK, F_BAN, F_UNBAN, F_ID_TEXT, F_FREE,
       F_RIGHTS, F_SET_RIGHTS, F_STATE, F_WORLD, F_CONTROLLER, F_TEXT, F_NOTICE, F_BUFF,
       F_EFFECT, F_ADD, F_SET_DATA, F_DIRTY, F_LEFT, F_SHIELD, F_SHIELD_HIT, F_SPIRIT, F_GAME_TIME, F_SPAN, F_IMBUE, F_ENCHANT, F_DATA, N_FUNCS };
#define USER "TSharedRef<FOnlineUser const, (ESPMode)1>"
static const char *const func[N_FUNCS] = {
    "USurvivalDifficultyComponent::UpdateCustomSettingsFromWorldSettings()",
    "USurvivalDifficultyComponent::UpdateDifficultySubsystem()",
    "FMemory::Realloc(void*, unsigned long, unsigned int)",
    "FName::FName(char16_t const*, EFindName)",
    "USurvivalDifficultyComponent::GetLifetimeReplicatedProps(TArray<FLifetimeProperty, TSizedDefaultAllocator<32> >&) const",
    "FEngineLoop::Tick()",
    "UEngine::TickDeferredCommands()",
    "UPlayerEncumbranceComponent::BeginPlay()",
    "UActorComponent::BeginPlay()",
    "UPlayerEncumbranceComponent::SetCurrentCarryWeight(float)",
    "UGameplayStatics::GetNumPlayerControllers(UObject const*)",
    "UProgressComponent::BeginPlay()",
    "UProgressComponent::Client_OnBuildingsUnlocked(TArray<FDominionDataAssetNetId, TSizedDefaultAllocator<32> > const&, bool)",
    "UProgressComponent::Client_OnRecipesUnlocked(TArray<FDominionDataAssetNetId, TSizedDefaultAllocator<32> > const&, bool)",
    "UProgressComponent::FireOnBuildingModeUnlocked()",
    "FBuildingStabilityState::UpdateZGroupStability(FBuildingStabilityState::FUpdateContext const&, FBuildingStabilityState::FZGroup&)",
    "BuildingStabilityHelpers::CalculateIsolatedStability(FBuildingStabilityNode const&, FBuildingStabilityState const&, BuildingStabilityHelpers::FCalculateContext const&)",
    "UBuildingStabilityComponent::TickStability(float)",
    "UBuildingStabilityComponent::TickComponent(float, ELevelTick, FActorComponentTickFunction*)",
    "FBuildingStabilityState::UpdateStability(FBuildingStabilityState::FUpdateContext const&)",
    "UGameplayStatics::GetGameInstance(UObject const*)",
    "FSubsystemCollectionBase::GetSubsystemInternal(UClass*) const",
    "UDomMatchmakerSubsystem::StaticClass()",
    "ADominionGameMode::PreLogin(FString const&, FString const&, FUniqueNetIdRepl const&, FString&)",
    "UDomMatchmakerSubsystem::GetPlayerBannedUsers() const",
    "FNetworkMatcherSession::FindUserWithNameInSession(FString const&) const",
    "FNetworkMatcherSession::RequestKickPlayer(" USER ")",
    "FNetworkMatcherSession::SessionRequestBanPlayer(ADominionPlayerControllerBase const*, " USER ", bool)",
    "FNetworkMatcherSession::RequestRemoveBanPlayer(" USER ")",
    "FUniqueNetIdEOS::ToString() const",
    "FMemory::Free(void*)",
    "UPrivilegeFunctionLibrary::TryGetPlayerPrivilegesForUniqueId(UObject const*, FUniqueNetIdRepl const&, FPlayerPrivileges&)",
    "UPrivilegeSubsystem::ApplyPrivileges(APlayerState&, FPlayerPrivileges)",
    "UPrivilegeFunctionLibrary::FindPlayerStateByUniqueId(UWorld const&, FUniqueNetIdRepl const&)",
    "UGameInstance::GetWorld() const",
    "GetPlayerControllerFromNetId(UWorld*, FUniqueNetIdRepl const&)",
    "FText::FromString(FString&&)",
    "ADominionPlayerController::Client_DisplayTextNotification(FGameplayTag const&, FText const&)",
    "UConsumableItemData::GetDuration(AActor const*, FGameplayTagContainer const&) const",
    "UDominionGameplayEffectsComponent::ApplyGameplayEffect(AActor*, UObject*, FDominionGameplayEffectHandle const&, bool)",
    "UDominionGameplayEffect::Add()",
    "UDominionGameplayEffect::SetInstancedData(FDominionGameplayEffectInstancedData const&)",
    "UEPushModelPrivate::MarkPropertyDirty(UObject const*, UEPushModelPrivate::FNetPushObjectId, int)",
    "UDominionGameplayEffect::GetRemainingTime() const",
    "UTempestShieldGameplayEffectInstance::StartOrRefreshEffect()",
    "UTempestShieldGameplayEffectInstance::ReduceShieldHealth(float)",
    "UFireSpiritGameplayEffectInstance::StartOrRefreshEffect()",
    "UInGameTimeFunctionLibrary::GetInGameTime(UObject const*)",
    "FDuration::ToTimespan() const",
    "UHeldEquipmentItem::ImbueHeldEquipmentEffect(UHeldEquipmentEffectData const*, ADominionPlayerController const*)",
    "UHeldEquipmentItem::SetHeldEquipmentEffect(EHeldEquipmentEffectCategory, UHeldEquipmentEffectData const*, TOptional<float>)",
    "UDominionGameplayEffect::GetData() const",
};
static struct { uintptr_t at, end; } found[N_FUNCS];

/* The start of a UObject. All but the flags stay the same for its whole life. */
struct object { void *vtable; uint32_t flags, index; void *class_, *name, *outer; };
#define DYING 0x40018000u /* garbage, or its destruction has begun */
struct held { char *at; struct object is; }; /* an object we remember, and how to know it again */
static struct held current;                   /* the component of the world that is running */

static void hold(struct held *h, char *at)
{
    h->at = at;
    memcpy(&h->is, at, sizeof h->is);
}

/* Runs in place of UpdateDifficultySubsystem(), on the game thread, server only. */
static void apply(char *component)
{
    hold(&current, component);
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

/* "Name=number", apart by ';' or on lines of their own; # starts a comment, to the end of
 * the line. An entry
 * it cannot use is skipped, and said. */
static void read_rules(const char *s)
{
    if (!strncmp(s, "\xef\xbb\xbf", 3)) s += 3; /* some editors put this first */
    while (*s) {
        s += strspn(s, "; \t\r\n");
        if (*s == '#') { s += strcspn(s, "\r\n"); continue; }
        size_t len = strcspn(s, ";#\r\n"), name = strcspn(s, "=;#\r\n");
        const char *next = s + len;
        while (len && (s[len - 1] == ' ' || s[len - 1] == '\t')) len--;
        const char *v = s + name + 1, *stop = s + len;
        while (v < stop && (*v == ' ' || *v == '\t')) v++;
        size_t vl = v < stop ? (size_t)(stop - v) : 0;
        while (name && (s[name - 1] == ' ' || s[name - 1] == '\t')) name--;
        char num[32], *end = num;
        float f = 0;
        int k = N_KNOWN;
        if (vl && vl < sizeof num && strspn(v, "0123456789.e-") >= vl) {
            memcpy(num, v, vl);
            num[vl] = 0;
            f = strtof(num, &end);
        }
        int own = vl == 7 && !memcmp(v, "default", 7); /* leave this rule to the world */
        if ((own || (end != num && !*end && f >= 0 && f <= 1e6f)) && !strncmp(s, "Difficulty.", 11))
            for (k = 0; k < N_KNOWN; k++)
                if (strlen(known[k]) == name - 11 && !memcmp(known[k], s + 11, name - 11)) break;
        if (name == sizeof REACH - 1 && !memcmp(s, REACH, name) && (own || (end != num && !*end && f >= 1 && f <= 100))) {
            reach = own ? 1 : f;
            reach_line = 1;
        } else if (name == sizeof BUFFS - 1 && !memcmp(s, BUFFS, name) && (own || (end != num && !*end && f >= 0.1f && f <= 100))) {
            buffs = own ? 1 : f;
        } else if (name == sizeof SPELLS - 1 && !memcmp(s, SPELLS, name) && (own || (end != num && !*end && f >= 0.1f && f <= 100))) {
            spells = own ? 1 : f;
        } else if (k < N_KNOWN) {
            n_rules += !own - asked[k];
            asked[k] = !own;
            value[k] = f; /* the last one wins */
        } else if (len) {
            SAY("skipped an entry: it takes a rule from the README and a number it allows\n");
            if (!strncasecmp(s, "maiServer.", 10) && !reach_line) reach_line = -1;
        }
        s = next;
    }
}

static char file[4096]; /* the rules file, as a full path: the game changes folder */
struct stamp { struct timespec at; off_t size; ino_t ino; };

#define UNREADABLE ((ino_t)-1)

/* ino is 0 when there is no file, UNREADABLE when we cannot tell or it is not a file. */
static struct stamp stamp(void)
{
    struct stat st;
    struct stamp none = { 0 };
    if (!*file) return none;
    if (stat(file, &st)) {
        if (errno != ENOENT) none.ino = UNREADABLE;
        return none;
    }
    if (!S_ISREG(st.st_mode)) {
        none.ino = UNREADABLE;
        return none;
    }
    return (struct stamp){ st.st_mtim, st.st_size, st.st_ino };
}

static int same(struct stamp a, struct stamp b)
{
    return a.at.tv_sec == b.at.tv_sec && a.at.tv_nsec == b.at.tv_nsec && a.size == b.size && a.ino == b.ino;
}

static char text[16384]; /* what the rules file says */

/* Reads the file into `text`; no file is an empty one. Returns why not, or 0. */
static const char *read_file(void)
{
    static char fresh[sizeof text];
    ssize_t len = 0;
    ino_t ino = stamp().ino;
    if (ino == UNREADABLE) return "cannot be read";
    if (ino) {
        int fd = open(file, O_RDONLY | O_CLOEXEC | O_NONBLOCK);
        if (fd < 0) return "cannot be read";
        len = read(fd, fresh, sizeof fresh);
        close(fd);
        if (len < 0) return "cannot be read";
        if (len == sizeof fresh) return "is too long, 16 KB is the most";
        if (memchr(fresh, 0, (size_t)len)) return "is not plain text"; /* UTF-16, or lost in a power cut */
    }
    memcpy(text, fresh, (size_t)len);
    text[len] = 0;
    return 0;
}

/* The rules from the environment, then the file's, which win. For the reach: the first call, at
 * the start, settles it. After that only a line in the file that we can use changes it. Anything
 * else leaves it as it is, unknown included. */
static void use_rules(int readable)
{
    static int settled;
    const char *env = getenv("MAISERVER_DW_RULES");
    float had = reach;
    memset(asked, 0, sizeof asked);
    n_rules = 0;
    buffs = spells = 1;
    reach = 1;
    reach_line = 0;
    if (env) read_rules(env);
    int env_line = reach_line;
    reach_line = 0;
    read_rules(text);
    if (reach_line == 1) reach_unknown = 0;
    else if (settled) {
        reach = had;
        if (reach_unknown || reach > 1)
            SAY("the building reach stays %s until the file gives a number, or the next start\n", reach_unknown ? "unknown" : "as it is");
    } else reach_unknown = !readable || reach_line < 0 || env_line < 0;
    settled = 1;
}

/* Is it still the object we saw? Read through the kernel, which answers "no" where
 * reading freed memory ourselves would stop the server. */
static int alive(const struct held *h)
{
    struct object now;
    struct iovec to = { &now, sizeof now }, from = { h->at, sizeof now };
    return h->at && process_vm_readv(getpid(), &to, 1, &from, 1, 0) == (ssize_t)sizeof now && !(now.flags & DYING) &&
           now.vtable == h->is.vtable && now.index == h->is.index && now.class_ == h->is.class_ &&
           now.name == h->is.name && now.outer == h->is.outer;
}

#define LOAD_AT 0xf8 /* a player's load inside the component; checked against the code before use */
#define NUDGE 0.0137f /* no real item weighs this, so the game setting the same number is unlikely */
static struct { struct held who; float was; } player[64];
#define N_PLAYERS (int)(sizeof player / sizeof *player)

/* Runs in place of UActorComponent::BeginPlay() when a player's encumbrance component starts. */
static void player_begins(char *component)
{
    int k = -1;
    for (int i = 0; i < N_PLAYERS; i++) {
        if (player[i].who.at == component) player[i].who.at = 0; /* never remember one twice */
        if (k < 0 && !alive(&player[i].who)) k = i;
    }
    if (k >= 0) {
        hold(&player[k].who, component);
        player[k].was = -1;
    }
    ((void (*)(char *))found[F_BASE_BEGIN].at)(component);
}

/* Makes every player's game draw its carry limit again: once with the load a touch
 * higher, then with the real one, unless the game has changed it in between. */
static void redraw(int back)
{
    void (*weigh)(char *, float) = (void *)found[F_WEIGH].at;
    for (int i = 0; i < N_PLAYERS; i++) {
        if (!alive(&player[i].who)) continue;
        float load;
        memcpy(&load, player[i].who.at + LOAD_AT, sizeof load);
        if (back) {
            if (player[i].was >= 0 && load == player[i].was + NUDGE) weigh(player[i].who.at, player[i].was);
            player[i].was = -1;
        } else if (load >= 0 && load < 1e5f) { /* above that it is lost in the rounding */
            player[i].was = load;
            weigh(player[i].who.at, load + NUDGE);
        }
    }
}

static struct held progress[N_PLAYERS]; /* each player's component for what they have unlocked */

/* Runs in place of UActorComponent::BeginPlay() when such a component starts. */
static void progress_begins(char *component)
{
    int k = -1;
    for (int i = 0; i < N_PLAYERS; i++) {
        if (progress[i].at == component) progress[i].at = 0;
        if (k < 0 && !alive(&progress[i])) k = i;
    }
    if (k >= 0) hold(&progress[k], component);
    ((void (*)(char *))found[F_BASE_BEGIN].at)(component);
}

/* Tells every player's game that `what` was unlocked, F_BUILDINGS or F_RECIPES: an empty list,
 * and "loaded, not earned", which the game sends as a character loads and marks nothing as new. With
 * `open` it first unlocks building as such, which does nothing where it already is. */
static void refresh(int what, int open)
{
    static const struct { void *data; int32_t num, max; } none;
    for (int i = 0; i < N_PLAYERS; i++) {
        if (!alive(&progress[i])) continue;
        if (open) ((void (*)(char *))found[F_BUILD_MODE].at)(progress[i].at);
        ((void (*)(char *, const void *, _Bool))found[what].at)(progress[i].at, &none, 1);
    }
}

static char status[4096]; /* where to say how many players are connected, as a full path */
static int can_count;

/* Says how many players are connected, when that changed. Each second, on the game thread. */
static void count_players(void)
{
    static int said = -1; /* what the file says; -1: there is none */
    static int failed;
    int n = alive(&current) ? ((int (*)(const char *))found[F_COUNT].at)(current.at) : -1;
    if (n == said) return;
    if (n < 0) {
        if (!unlink(status) || errno == ENOENT) said = -1;
        return;
    }
    /* A new file in one step: a reader never sees half of one. */
    char fresh[sizeof status + 8], line[32];
    snprintf(fresh, sizeof fresh, "%s.new", status);
    int len = snprintf(line, sizeof line, "{\"players\":%d}\n", n);
    int fd = open(fresh, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC | O_NOFOLLOW, 0644);
    int ok = fd >= 0 && write(fd, line, (size_t)len) == len;
    if (fd >= 0 && close(fd)) ok = 0;
    if (ok && !rename(fresh, status)) {
        said = n;
        failed = 0;
        return;
    }
    /* An old number is worse than none. It is tried again in a second. */
    if (!unlink(status) || errno == ENOENT) said = -1;
    if (!failed) SAY("the status file cannot be written\n");
    failed = 1;
}

static void players(void);
static struct stamp seen;
static int can_redraw, can_refresh, can_players;
static int changed; /* the file has news, or could not be read yet */

static float *reach_loss;                 /* beside the stubs, where the game's code can read it */
static volatile unsigned char *all_dirty, *all_now; /* two switches of the game: work out every piece again, at once */
static unsigned char had_dirty, had_now;  /* as the game had them */
static int can_reach;
static int recount; /* frames for which they are still on */

static void freeze(int on);

/* Gives the game the reach the file asks for, and has it work out every building again. */
static void use_reach(void)
{
    freeze(reach_unknown || (reach > 1 && !can_reach));
    if (!can_reach || reach_unknown) return;
    __atomic_store_n((uint32_t *)reach_loss, ((union { float f; uint32_t u; }){ 1 / reach }).u, __ATOMIC_RELAXED);
    if (!recount) {
        had_dirty = *all_dirty;
        had_now = *all_now;
    }
    *all_dirty = *all_now = 1;
    recount = 30;
    SAY("applied: " REACH " = %g\n", (double)reach);
}

static int can_buff;
static float lengths[16]; /* the normal lengths already in the log since the last change */
static int n_lengths;

/* Runs in place of UConsumableItemData::GetDuration(): the item's seconds (+0x2e0) times what the
 * game itself makes of them for this player (slot 0x338), times ours. */
static float buff_length(const char *item, const void *who, const void *tags)
{
    float normal = *(const float *)(item + 0x2e0) * (*(float (*const *const *)(const char *, const void *, const void *))item)[0x338 / 8](item, who, tags);
    if (buffs == 1) return normal;
    int i = 0;
    while (i < n_lengths && lengths[i] != normal) i++;
    if (i == n_lengths && i < (int)(sizeof lengths / sizeof *lengths)) {
        lengths[n_lengths++] = normal;
        SAY("a buff of %g seconds now lasts %g\n", (double)normal, (double)(normal * buffs));
    }
    return normal * buffs;
}

static void use_buffs(void)
{
    n_lengths = 0;
    if (can_buff) SAY("applied: " BUFFS " = %g\n", (double)buffs);
    else SAY("skipped " BUFFS ": it does not work on this game build\n");
}

/* What SPELLS covers: effects with a length, by the name of their class; what is put on a weapon, by
 * the name of its data; and the two with a timer of their own. */
enum { S_EFFECT = 3, S_ENCHANT = 8, S_SHIELD = S_ENCHANT, S_SPIRIT, N_SPELLS };
static const char *const spell[N_SPELLS] = {
    "GE_Vengeance_C", "GE_ShadowVeil_C", "GE_DetectOreAlt_C",
    "HEED_EnchantWeaponAir", "HEED_EnchantWeaponEarth", "HEED_EnchantWeaponFire", "HEED_EnchantWeaponWater", "HEED_CorruptionArrows",
    "Tempest Shield", "Fire Spirit",
};
static char can_spell[N_SPELLS];
static float said_spell[N_SPELLS][2]; /* normal lengths in the log since the last change; the shield has two */

/* Which of spell[from] to spell[to - 1] this object is, or -1. */
static int which_spell(const char *object, int from, int to)
{
    static uint32_t tag[S_ENCHANT][2];
    for (int i = from; i < to; i++) {
        if (!tag[i][0]) { /* the game learns a name when it loads the thing, so it may come later */
            uint16_t wide[64];
            int k = 0;
            do wide[k] = (unsigned char)spell[i][k]; while (spell[i][k++]);
            ((void (*)(uint32_t *, const uint16_t *, int))found[F_FNAME].at)(tag[i], wide, 0);
        }
        if (tag[i][0] && !memcmp(object + offsetof(struct object, name), tag[i], sizeof tag[i])) return i;
    }
    return -1;
}

static void say_spell(int i, double normal, const char *unit)
{
    int k = said_spell[i][0] != 0;
    if (said_spell[i][0] == (float)normal || said_spell[i][1] != 0) return;
    said_spell[i][k] = (float)normal;
    SAY("%s of %g %s now lasts %g\n", spell[i], normal, unit, normal * spells);
}

/* Runs in place of UDominionGameplayEffect::Add() for each effect that is applied. The data class is at
 * +0x68, the kind at +0x70 (2: it has a length), the seconds at +0x74, its start at +0x12c (-1: none yet). */
static _Bool effect_added(char *effect)
{
    _Bool (*add)(char *) = (void *)found[F_ADD].at;
    void (*dirty)(char *, uint64_t, int) = (void *)found[F_DIRTY].at;
    const char *data = *(char **)(effect + 0x68);
    float *seconds = (float *)(effect + 0x74), normal = *seconds;
    if (spells == 1 || effect[0x70] != 2 || !data || *(float *)(effect + 0x12c) >= 0 || !(normal > 0)) return add(effect);
    int i = which_spell(data, 0, S_EFFECT);
    if (i < 0) return add(effect);
    say_spell(i, normal, "seconds");
    *seconds = normal * spells;
    dirty(effect, *(uint64_t *)(effect + 0x30), 3); /* as SetInstancedData() does: players get it */
    if (add(effect)) return 1;
    *seconds = normal; /* it was refused, and may be tried again */
    return 0;
}

static double span(const void *length) { return (double)((int64_t (*)(const void *))found[F_SPAN].at)(length); }

/* Runs in place of FDuration::ToTimespan() for the timers of the shield and the spirit. */
static int64_t spell_span(const void *length) { return (int64_t)(span(length) * spells); }

/* What a hit takes off a shield is a share of its length, so a longer one takes as many hits. That is
 * the length it was cast with: the rule can have changed since. */
static struct { struct held who; float times; } shields[N_PLAYERS];
static float hit_times = 1;

static void shield_begins(char *effect)
{
    int k = -1;
    for (int i = 0; i < N_PLAYERS; i++) {
        if (shields[i].who.at == effect) shields[i].who.at = 0; /* an older one that was here */
        if (k < 0 && !alive(&shields[i].who)) k = i;
    }
    if (k < 0) return;
    hold(&shields[k].who, effect);
    shields[k].times = spells;
}

/* Runs in place of UDominionGameplayEffect::GetData() in ReduceShieldHealth(), just before `hit_span`. */
static const char *shield_hit(const char *effect)
{
    hit_times = spells;
    for (int i = 0; i < N_PLAYERS; i++) if (shields[i].who.at == effect) hit_times = shields[i].times;
    return ((const char *(*)(const char *))found[F_DATA].at)(effect);
}

static int64_t hit_span(const void *length) { return (int64_t)(span(length) * hit_times); }

/* The start to write down for one of these two: now, and the extra time. `at` is where its data keeps
 * the length. 0 would say that it is not on. */
static int64_t later(int i, const char *effect, int at)
{
    int64_t now = ((int64_t (*)(const char *))found[F_GAME_TIME].at)(effect);
    const char *data = spells == 1 || !now ? 0 : ((const char *(*)(const char *))found[F_DATA].at)(effect);
    if (!data) return now;
    double length = span(data + at);
    say_spell(i, length / 36e9, "game hours");
    now += (int64_t)(length * (spells - 1));
    return now ? now : 1;
}

/* Run in place of UInGameTimeFunctionLibrary::GetInGameTime() as the two start. */
static int64_t shield_start(char *effect)
{
    shield_begins(effect);
    return later(S_SHIELD, effect, 0x1b4);
}
static int64_t spirit_start(const char *effect) { return later(S_SPIRIT, effect, 0x1c0); }

struct limit { float seconds; _Bool is; }; /* TOptional<float> */

/* Runs in place of SetHeldEquipmentEffect() when something with a time limit is put on a weapon. */
static void enchanted(void *item, int category, const char *data, struct limit *limit)
{
    int i = spells == 1 || !limit->is ? -1 : which_spell(data, S_EFFECT, S_ENCHANT);
    if (i >= 0) {
        say_spell(i, limit->seconds, "seconds");
        limit->seconds *= spells;
    }
    ((void (*)(void *, int, const char *, void *))found[F_ENCHANT].at)(item, category, data, limit);
}

static void use_spells(void)
{
    int n = 0;
    memset(said_spell, 0, sizeof said_spell);
    for (int i = 0; i < N_SPELLS; i++) n += can_spell[i];
    if (n) SAY("applied: " SPELLS " = %g\n", (double)spells);
    for (int i = 0; i < N_SPELLS; i++) if (!can_spell[i]) SAY("skipped " SPELLS " for %s: it does not work on this game build\n", spell[i]);
}

/* Is it a rule that a menu shows? F_BUILDINGS, F_RECIPES or 0. */
static int menu_of(int rule)
{
    return !strcmp(known[rule], "Progression.AllBuildingPiecesUnlocked") ? F_BUILDINGS :
           !strcmp(known[rule], "Progression.AllCraftingRecipesUnlocked") ? F_RECIPES : 0;
}

/* Runs in place of UEngine::TickDeferredCommands(), once a frame on the game thread. */
static void tick(void *engine)
{
    static int64_t next;
    static const char *told;
    static int redraws; /* 3: a rule just changed, 2: nudge, 1: put back. The rule gets a second's start */
    static int buildings, recipes; /* seconds until those menus are refreshed; 0: no need */
    static int build_on; /* the building rule was turned on, not off */
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC_COARSE, &t);
    int64_t ms = (int64_t)t.tv_sec * 1000 + t.tv_nsec / 1000000;
    if (recount && !--recount) {
        *all_dirty = had_dirty;
        *all_now = had_now;
    }
    if (ms >= next) {
        struct stamp now = stamp();
        next = ms + 1000;
        if (can_count) count_players();
        if (can_players) players();
        if (redraws && --redraws) redraw(redraws == 1);
        if (buildings && !--buildings) refresh(F_BUILDINGS, build_on);
        if (recipes && !--recipes) refresh(F_RECIPES, 0);
        if (!same(now, seen)) {
            seen = now;
            changed = 1; /* read it once it has been still for a second: it may be half written */
            told = 0;
        } else if (changed) {
            const char *err = read_file(); /* until it can be read, the rules stay as they are */
            if (err && err != told) SAY("the rules file %s, nothing changed\n", told = err);
            if (!err) {
                float had[N_KNOWN], had_reach = reach, had_buffs = buffs, had_spells = spells;
                int had_unknown = reach_unknown;
                char had_asked[N_KNOWN];
                int differs = 0, menus[2] = { 0, 0 };
                memcpy(had, value, sizeof had);
                memcpy(had_asked, asked, sizeof had_asked);
                changed = 0;
                told = 0;
                use_rules(1);
                for (int i = 0; i < N_KNOWN; i++) {
                    if (asked[i] == had_asked[i] && (!asked[i] || value[i] == had[i])) continue;
                    differs = 1;
                    if (menu_of(i) == F_BUILDINGS) {
                        menus[0] = 1;
                        build_on = asked[i] && value[i] > 0;
                    }
                    menus[1] |= menu_of(i) == F_RECIPES;
                }
                if (reach != had_reach || reach_unknown != had_unknown) use_reach();
                if (buffs != had_buffs) use_buffs();
                if (spells != had_spells) use_spells();
                if (differs && alive(&current)) {
                    SAY("the rules file changed\n");
                    ((void (*)(char *))found[F_COPY].at)(current.at);
                    if (can_redraw) {
                        if (redraws == 2) redraw(1); /* never lose the load to go back to */
                        redraws = 3;
                    }
                    if (can_refresh && menus[0]) buildings = 2;
                    if (can_refresh && menus[1]) recipes = 2;
                } else if (differs) SAY("the rules file changed, for the next world that starts\n");
            }
        }
    }
    ((void (*)(void *))found[F_DEFER].at)(engine);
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
            if (!q) break;
            if ((q == p + names || q[-1] == '\n') && q + len < p + size && q[len] == '\n') break;
        }
        if (!q && f < N_NEEDED) err = "a function it needs is gone"; /* go on: see `freeze` */
        if (!q) left--;
        want[f] = q ? (uint32_t)(q - p - names) : UINT32_MAX;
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
    for (int f = 0; f < N_NEEDED; f++) if (!found[f].end && !err) err = "a function it needs has no address";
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

static int in_code(int f, const struct image *im, size_t most)
{
    return found[f].at >= im->code && found[f].end <= im->code_end && found[f].end > found[f].at && found[f].end - found[f].at <= most;
}

/* The one call from function `in` to function `to`, or 0 if there are none or several. */
static unsigned char *only_call(int in, int to)
{
    unsigned char *call = 0;
    for (unsigned char *c = (void *)found[in].at; c + 5 <= (unsigned char *)found[in].end; c++) {
        int32_t rel;
        if (*c != 0xe8) continue;
        memcpy(&rel, c + 1, 4);
        if ((uintptr_t)(c + 5) + (intptr_t)rel != found[to].at) continue;
        if (call) return 0;
        call = c;
    }
    return call;
}

/* Changes a few bytes of the game's code. It asks for write AND execute at once: a
 * system that forbids this says so before anything is changed, and the page never
 * stops being runnable. */
static int poke(unsigned char *at, const void *bytes, size_t n)
{
    uintptr_t page = (uintptr_t)sysconf(_SC_PAGESIZE), from = (uintptr_t)at & ~(page - 1);
    size_t len = (((uintptr_t)at + n + page - 1) & ~(page - 1)) - from;
    if (mprotect((void *)from, len, PROT_READ | PROT_WRITE | PROT_EXEC)) return 0;
    memcpy(at, bytes, n);
    if (mprotect((void *)from, len, PROT_READ | PROT_EXEC)) SAY("note: one page of code stayed writable\n");
    __builtin___clear_cache((char *)at, (char *)at + n);
    return 1;
}

static unsigned char *stubs; /* a page near the game's code: a call reaches 2 GB, and this library is further away */

static void write_stub(int i, uintptr_t to)
{
    unsigned char *p = stubs + i * 16;
    memcpy(p, "\x48\xb8", 2);       /* mov rax, to */
    memcpy(p + 2, &to, 8);
    memcpy(p + 10, "\xff\xe0", 2);  /* jmp rax */
}

static int point_at_stub(unsigned char *call, int i)
{
    int32_t rel = (int32_t)((intptr_t)(stubs + i * 16) - (intptr_t)(call + 5));
    return poke(call + 1, &rel, 4);
}

/* The parts that let a rule change while the world runs. Returns why not, or 0. */
static const char *install_live(const struct image *im)
{
    if (!in_code(F_PROPS, im, 1024) || !in_code(F_TICK, im, 65536) || !in_code(F_DEFER, im, 65536)) return "a function it needs is gone";
    /* FDoRepLifetimeParams on the stack: not push based, no other callback, and
     *   mov dword [rsp+0x10], COND_InitialOnly */
    static const unsigned char push[] = { 0xc6, 0x44, 0x24, 0x18, 0 };
    static const unsigned char once[] = { 0xc7, 0x44, 0x24, 0x10, 1, 0, 0, 0 };
    unsigned char *p = (void *)found[F_PROPS].at;
    size_t len = found[F_PROPS].end - found[F_PROPS].at;
    unsigned char *cond = memmem(p, len, once, sizeof once);
    if (!cond || !memmem(p, len, push, sizeof push) || memmem(cond + 1, len - (size_t)(cond + 1 - p), once, sizeof once))
        return "how the game sends its rules has changed";
    unsigned char *call = only_call(F_TICK, F_DEFER);
    if (!call) return "the game's main loop has changed";
    /* `alive` must work here: some containers forbid the call it makes. */
    struct object test;
    struct iovec to = { &test, sizeof test }, from = { stubs, sizeof test };
    if (process_vm_readv(getpid(), &to, 1, &from, 1, 0) != (ssize_t)sizeof test) return "not allowed to check the game's memory";
    /* The sending first: on its own it changes nothing, as the list stays the same. */
    if (!poke(cond + 4, "", 1) || !point_at_stub(call, 1)) return "not allowed to change code";

    /* The players' screens: movss xmm1,[rdi+0xf8]; ucomiss xmm1,xmm0 opens SetCurrentCarryWeight. */
    static const unsigned char weigh[] = { 0xf3, 0x0f, 0x10, 0x8f, LOAD_AT, 0, 0, 0, 0x0f, 0x2e, 0xc8 };
    unsigned char *begin = 0;
    if (in_code(F_BEGIN, im, 8192) && in_code(F_BASE_BEGIN, im, 65536) && in_code(F_WEIGH, im, 1024) &&
        found[F_WEIGH].end - found[F_WEIGH].at > sizeof weigh && !memcmp((void *)found[F_WEIGH].at, weigh, sizeof weigh))
        begin = only_call(F_BEGIN, F_BASE_BEGIN);
    can_redraw = begin && point_at_stub(begin, 2);
    if (!can_redraw) SAY("note: a changed carry limit shows on a player's screen once their load changes\n");

    /* The menus. These three are only called, so their openings must match. The two messages: push
     * rbp, r15, r14, rbx; sub rsp,0x28; mov ebp,edx (the flag); mov rbx,rdi; xorps xmm0,xmm0. The
     * unlocking: push rbp, r15, r14, r12, rbx; sub rsp,0x10; cmp byte [rdi+0x930],0; je */
    static const unsigned char send[] = { 0x55, 0x41, 0x57, 0x41, 0x56, 0x53, 0x48, 0x83, 0xec, 0x28, 0x89, 0xd5, 0x48, 0x89, 0xfb, 0x0f, 0x57, 0xc0 };
    static const unsigned char unlock[] = { 0x55, 0x41, 0x57, 0x41, 0x56, 0x41, 0x54, 0x53, 0x48, 0x83, 0xec, 0x10, 0x80, 0xbf, 0x30, 0x09, 0, 0, 0, 0x74 };
    begin = 0;
    if (in_code(F_PROGRESS, im, 8192) && in_code(F_BASE_BEGIN, im, 65536) && in_code(F_BUILDINGS, im, 1024) && in_code(F_RECIPES, im, 1024) &&
        found[F_BUILDINGS].end - found[F_BUILDINGS].at > sizeof send && !memcmp((void *)found[F_BUILDINGS].at, send, sizeof send) &&
        found[F_RECIPES].end - found[F_RECIPES].at > sizeof send && !memcmp((void *)found[F_RECIPES].at, send, sizeof send) &&
        in_code(F_BUILD_MODE, im, 1024) && found[F_BUILD_MODE].end - found[F_BUILD_MODE].at > sizeof unlock &&
        !memcmp((void *)found[F_BUILD_MODE].at, unlock, sizeof unlock))
        begin = only_call(F_PROGRESS, F_BASE_BEGIN);
    can_refresh = begin && point_at_stub(begin, 3);
    if (!can_refresh) SAY("note: unlocked building pieces and recipes show in a player's menu once they join again\n");

    /* The count is only called, so its opening must match: push rax; mov rsi,rdi;
     * mov rdi,[GEngine]; mov edx,1; call GetWorldFromContextObject; test rax,rax */
    static const unsigned char count1[] = { 0x50, 0x48, 0x89, 0xfe, 0x48, 0x8b, 0x3d };
    static const unsigned char count2[] = { 0xba, 1, 0, 0, 0, 0xe8 };
    static const unsigned char count3[] = { 0x48, 0x85, 0xc0 };
    const unsigned char *n = (void *)found[F_COUNT].at;
    can_count = *status && in_code(F_COUNT, im, 256) && found[F_COUNT].end - found[F_COUNT].at >= 24 &&
                !memcmp(n, count1, sizeof count1) && !memcmp(n + 11, count2, sizeof count2) && !memcmp(n + 21, count3, sizeof count3);
    if (*status && !can_count) SAY("note: players cannot be counted on this game build\n");
    return 0;
}

/* Stops the game working out strengths, or lets it again: the function that does so each frame,
 * and returns nothing, returns at once. Pieces then stand with the strength they were saved
 * with; a new one has the most it can have, so what is built meanwhile can fall afterwards.
 * (Stopping only their fall would save a strength of 0, and the game lets such a piece
 * fall at its next start, whatever holds it by then.) At the start, or on the game thread,
 * where that function runs. */
static void freeze(int on)
{
    static struct image im;
    static int frozen;
    static unsigned char first;
    unsigned char *at = (void *)found[F_STABILITY].at;
    if (on == frozen) return;
    if (on) {
        /* The symbol file must fit this build to the byte: the frame function goes exactly here,
         * by call or by jump, and from here one call goes to the working out. */
        if (!im.code) dl_iterate_phdr(first_image, &im);
        int fits = 0;
        if (in_code(F_STABILITY, &im, 1024) && in_code(F_STABILITY_TICK, &im, 1024) && in_code(F_UPDATE, &im, 65536) && only_call(F_STABILITY, F_UPDATE))
            for (unsigned char *c = (void *)found[F_STABILITY_TICK].at; c + 5 <= (unsigned char *)found[F_STABILITY_TICK].end; c++) {
                int32_t rel;
                memcpy(&rel, c + 1, 4);
                if ((*c == 0xe8 || *c == 0xe9) && (uintptr_t)(c + 5) + (intptr_t)rel == found[F_STABILITY].at) fits = 1;
            }
        if (fits) first = *at;
        frozen = fits && poke(at, "\xc3", 1);
    } else frozen = !poke(at, &first, 1);
    const char *why = reach_unknown ? "the building reach in the file cannot be read" : "building reach does not work on this game build";
    if (!on) SAY("%s\n", frozen ? "buildings stay as they are until the next start" : "buildings follow their support again");
    else SAY("%s: %s\n", why, frozen ? "nothing falls for now, but what is built or loses its support meanwhile can fall later" : "buildings that need it may fall");
}

/* Puts a call to stub i in place of the one `mulss xmmN,[rsp+0x50]` (loss times distance) of f. */
static unsigned char *loss_at(int f, int reg, const struct image *im)
{
    const unsigned char mul[] = { 0xf3, 0x0f, 0x59, (unsigned char)(0x44 | reg << 3), 0x24, 0x50 };
    /* behind it: subss xmmM,xmmN; xorps xmm0,xmm0; maxss xmm0,xmmM */
    static const unsigned char then[] = { 0x0f, 0x57, 0xc0, 0xf3, 0x0f, 0x5f };
    if (!in_code(f, im, 8192)) return 0;
    unsigned char *p = (void *)found[f].at;
    size_t len = found[f].end - found[f].at;
    unsigned char *m = memmem(p, len, mul, sizeof mul);
    if (!m || memmem(m + 1, len - (size_t)(m + 1 - p), mul, sizeof mul)) return 0;
    if ((size_t)(m - p) + sizeof mul + 4 + sizeof then > len || memcmp(m + sizeof mul, "\xf3\x0f\x5c", 3) ||
        memcmp(m + sizeof mul + 4, then, sizeof then)) return 0;
    return m;
}

/* mulss xmmN,[rsp+0x58] (the call moved it by 8); mulss xmmN,[rip+reach_loss]; ret */
static void write_loss_stub(int i, int reg)
{
    unsigned char *p = stubs + i * 16;
    int32_t rel = (int32_t)((unsigned char *)reach_loss - (p + 14));
    memcpy(p, "\xf3\x0f\x59\x44\x24\x58\xf3\x0f\x59\x05", 10);
    p[3] |= (unsigned char)(reg << 3);
    p[9] |= (unsigned char)(reg << 3);
    memcpy(p + 10, &rel, 4);
    p[14] = 0xc3;
}

static int call_stub(unsigned char *at, int i)
{
    unsigned char c[6] = { 0xe8, 0, 0, 0, 0, 0x90 };
    int32_t rel = (int32_t)((intptr_t)(stubs + i * 16) - (intptr_t)(at + 5));
    memcpy(c + 1, &rel, 4);
    return poke(at, c, sizeof c);
}

/* At every start, before the game has threads: with a reach of 1 it changes no result. */
static void install_reach(const struct image *im)
{
    unsigned char *spread = loss_at(F_SPREAD, 1, im), *single = loss_at(F_SINGLE, 2, im);
    /* The two switches, as the game reads them into its settings for one round:
     *   movzx eax,[dirty]; mov [rsp+0xd],al; movzx eax,[now]; mov [rsp+0xe],al */
    unsigned char *sw = 0;
    if (in_code(F_STABILITY, im, 1024))
        for (unsigned char *c = (void *)found[F_STABILITY].at; c + 22 <= (unsigned char *)found[F_STABILITY].end && !sw; c++)
            if (!memcmp(c, "\x0f\xb6\x05", 3) && !memcmp(c + 7, "\x88\x44\x24\x0d\x0f\xb6\x05", 7) && !memcmp(c + 18, "\x88\x44\x24\x0e", 4)) sw = c;
    if (spread && single && sw) {
        int32_t a, b;
        memcpy(&a, sw + 3, 4);
        memcpy(&b, sw + 14, 4);
        all_dirty = sw + 7 + a;
        all_now = sw + 18 + b;
        *reach_loss = 1 / reach;
        can_reach = call_stub(spread, 4) && call_stub(single, 5);
        if (!can_reach) *reach_loss = 1; /* one of the two may be in place */
    }
    if (can_reach && reach > 1) SAY("applied: " REACH " = %g\n", (double)reach);
    freeze(reach_unknown || (reach > 1 && !can_reach));
}

/* At every start, before the game has threads. The whole function must be the one we know. */
static void install_buffs(const struct image *im)
{
    /* push rax; movss xmm0,[rdi+0x2e0]; movss [rsp+4],xmm0; mov rax,[rdi]; call [rax+0x338];
     * mulss xmm0,[rsp+4]; pop rax; ret */
    static const unsigned char is[] = { 0x50, 0xf3, 0x0f, 0x10, 0x87, 0xe0, 0x02, 0, 0, 0xf3, 0x0f, 0x11, 0x44, 0x24, 0x04, 0x48, 0x8b, 0x07,
                                        0xff, 0x90, 0x38, 0x03, 0, 0, 0xf3, 0x0f, 0x59, 0x44, 0x24, 0x04, 0x58, 0xc3 };
    unsigned char *at = (void *)found[F_BUFF].at, jump[5] = { 0xe9 };
    if (in_code(F_BUFF, im, 64) && found[F_BUFF].end - found[F_BUFF].at >= sizeof is && !memcmp(at, is, sizeof is)) {
        int32_t rel = (int32_t)((intptr_t)(stubs + 6 * 16) - (intptr_t)(at + sizeof jump));
        memcpy(jump + 1, &rel, 4);
        can_buff = poke(at, jump, sizeof jump);
    }
    if (buffs != 1) use_buffs();
}

/* The one call from `in` to `to`, if these bytes stand before and after it. */
static unsigned char *call_between(int in, int to, const void *before, size_t n, const void *after, size_t m)
{
    unsigned char *call = only_call(in, to);
    if (!call || call < (unsigned char *)found[in].at + n || call + 5 + m > (unsigned char *)found[in].end) return 0;
    return !memcmp(call - n, before, n) && !memcmp(call + 5, after, m) ? call : 0;
}

/* Each way a spell ends on its own: one that a game update moved leaves the others working. */
static void install_spells(const struct image *im)
{
#define BYTES(s) s, sizeof s - 1
    int ok = in_code(F_SPAN, im, 64) && in_code(F_GAME_TIME, im, 64) && in_code(F_DATA, im, 256) && in_code(F_SHIELD_HIT, im, 8192) && only_call(F_SHIELD_HIT, F_DATA);

    /* Effects with a length. Add: pushes; sub rsp,0x40; mov rbx,rdi; mov r14,[rdi+0x68]. What is left:
     * movzx ecx,[rsi+0x70]; cmp ecx,2 .. movss xmm0,[rsi+0x12c]; xorps; ucomiss; jb; addss xmm0,[rsi+0x74].
     * SetInstancedData: .. add rdi,0x70; call; mov rsi,[rbx+0x30]; mov rdi,rbx; mov edx,3; pop rbx; jmp dirty */
    static const char add[] = "\x55\x41\x57\x41\x56\x41\x54\x53\x48\x83\xec\x40\x48\x89\xfb\x4c\x8b\x77\x68";
    static const char kind[] = "\x0f\xb6\x4e\x70\x83\xf9\x02";
    static const char left[] = "\xf3\x0f\x10\x86\x2c\x01\0\0\x0f\x57\xc9\x0f\x2e\xc1\x72\xda\xf3\x0f\x58\x46\x74";
    static const char set1[] = "\x53\x48\x89\xfb\x48\x83\xc7\x70\xe8", set2[] = "\x48\x8b\x73\x30\x48\x89\xdf\xba\x03\0\0\0\x5b\xe9";
    if (in_code(F_EFFECT, im, 16384) && in_code(F_ADD, im, 8192) && in_code(F_SET_DATA, im, 64) && in_code(F_DIRTY, im, 4096) && in_code(F_LEFT, im, 4096)) {
        const unsigned char *a = (void *)found[F_ADD].at, *s = (void *)found[F_SET_DATA].at, *l = (void *)found[F_LEFT].at;
        int32_t rel = 0;
        if (found[F_SET_DATA].end - found[F_SET_DATA].at >= 31) memcpy(&rel, s + 27, 4);
        unsigned char *call = call_between(F_EFFECT, F_ADD, BYTES("\x4c\x89\xf7"), BYTES("\x84\xc0"));
        if (call && rel && !memcmp(a, add, sizeof add - 1) && !memcmp(s, set1, sizeof set1 - 1) && !memcmp(s + 13, set2, sizeof set2 - 1) &&
            (uintptr_t)(s + 31) + (intptr_t)rel == found[F_DIRTY].at && found[F_LEFT].end - found[F_LEFT].at > 0x45 &&
            !memcmp(l + 0x11, kind, sizeof kind - 1) && !memcmp(l + 0x30, left, sizeof left - 1) && point_at_stub(call, 7))
            memset(can_spell, 1, S_EFFECT);
    }

    /* The shield and the spirit: mov rdi,rbx; call GetInGameTime; mov [rbx+start],rax   and
     * add r14 or r15,length; mov rdi,it; call ToTimespan; mov [rsp+0x18],rax (after a hit: movss xmm1,[rsp+4]) */
    if (ok && in_code(F_SHIELD, im, 8192)) {
        unsigned char *begin = call_between(F_SHIELD, F_GAME_TIME, BYTES("\x48\x89\xdf"), BYTES("\x48\x89\x83\xe8\x01\0\0"));
        unsigned char *timer = call_between(F_SHIELD, F_SPAN, BYTES("\x49\x81\xc6\xb4\x01\0\0\x4c\x89\xf7"), BYTES("\x48\x89\x44\x24\x18"));
        unsigned char *hit = call_between(F_SHIELD_HIT, F_SPAN, BYTES("\x49\x81\xc7\xb4\x01\0\0\x4c\x89\xff"), BYTES("\xf3\x0f\x10\x4c\x24\x04"));
        unsigned char *get = only_call(F_SHIELD_HIT, F_DATA); /* `ok` says there is one */
        can_spell[S_SHIELD] = begin && timer && hit && point_at_stub(get, 12) && point_at_stub(hit, 13) && point_at_stub(timer, 8) && point_at_stub(begin, 9);
    }
    if (ok && in_code(F_SPIRIT, im, 8192)) {
        unsigned char *begin = call_between(F_SPIRIT, F_GAME_TIME, BYTES("\x48\x89\xdf"), BYTES("\x48\x89\x83\xd8\x01\0\0"));
        unsigned char *timer = call_between(F_SPIRIT, F_SPAN, BYTES("\x49\x81\xc7\xc0\x01\0\0\x4c\x89\xff"), BYTES("\x48\x89\x44\x24\x18"));
        can_spell[S_SPIRIT] = begin && timer && point_at_stub(timer, 8) && point_at_stub(begin, 10);
    }

    /* The first of two calls, the one with a limit: cmp byte [rbx+0x62],0; je; movss xmm0,[rbx+0x64]; xorps;
     * ucomiss; jbe; movss [rsp+8],xmm0; mov byte [rsp+0xc],1; movzx esi,al; lea rcx,[rsp+8]; mov rdi,r14;
     * mov rdx,rbx; call */
    static const char limit[] = "\x80\x7b\x62\0\x74\x44\xf3\x0f\x10\x43\x64\x0f\x57\xc9\x0f\x2e\xc1\x76\x37\xf3\x0f\x11\x44\x24\x08"
                                "\xc6\x44\x24\x0c\x01\x0f\xb6\xf0\x48\x8d\x4c\x24\x08\x4c\x89\xf7\x48\x89\xda\xe8";
    if (in_code(F_IMBUE, im, 4096) && in_code(F_ENCHANT, im, 16384)) {
        unsigned char *p = (void *)found[F_IMBUE].at, *end = (void *)found[F_IMBUE].end;
        unsigned char *m = memmem(p, (size_t)(end - p), limit, sizeof limit - 1);
        int32_t rel;
        if (m && m + sizeof limit + 3 <= end) {
            unsigned char *call = m + sizeof limit - 2;
            memcpy(&rel, call + 1, 4);
            if ((uintptr_t)(call + 5) + (intptr_t)rel == found[F_ENCHANT].at && point_at_stub(call, 11)) memset(can_spell + S_EFFECT, 1, S_ENCHANT - S_EFFECT);
        }
    }
#undef BYTES
    if (spells != 1) use_spells();
}

/* ---- players ----
 *
 * The game's own lists, inside its FNetworkMatcherSession. Their places are checked against the
 * code before use. All of this runs on the game thread, from `tick`. */
#define SESSION_AT 0x718  /* the session inside the matchmaker subsystem */
#define ONLINE_AT 0x148   /* a map: who is on */
#define BANNED_AT 0x298   /* a map: who is banned */
#define KICKED_AT 0x288   /* an array: who was kicked, for a minute */
#define SERVICES_AT 0x388 /* the online services; without them the game does none of this */
#define SERVICES2_AT 0x398
#define ADMIN 1           /* EPlayerPrivilege */
#define OWNER 128

struct string { uint16_t *data; int32_t num, max; };       /* FString; num counts the closing 0 */
struct shared { void **thing; char *count; };              /* TSharedRef: the thing, and who counts its users */
struct net_id { void *vtable; void **id; char *count; unsigned char kind, pad[7]; uint64_t more[2]; }; /* FUniqueNetIdRepl */
struct user { struct { void *vtable; void **id; char *count; uint64_t kind; } key; struct shared who; uint64_t links; }; /* one entry of a map */
struct map { struct user *data; int32_t num, max; uint32_t bits[4], *more_bits; int32_t n_bits, max_bits, first_free, n_free; };
struct kicked { struct shared who; double until; };
_Static_assert(sizeof(struct user) == 0x38 && offsetof(struct user, who) == 0x20 && sizeof(struct net_id) == 0x30 && offsetof(struct map, n_bits) == 0x28, "layout");

static char folder[3900]; /* where the list, the requests and the answers are, as a full path */
static int can_say; /* messages work on this build */

static void free_string(struct string *s)
{
    if (s->data) ((void (*)(void *))found[F_FREE].at)(s->data);
}

/* The game's session, or 0 while there is none that works. */
static char *session(void)
{
    if (!alive(&current)) return 0;
    char *game = ((char *(*)(const char *))found[F_GAME].at)(current.at);
    if (!game) return 0;
    void *class = ((void *(*)(void))found[F_MATCHER].at)();
    char *matcher = class ? ((char *(*)(char *, void *))found[F_SUBSYSTEM].at)(game + 0x100, class) : 0;
    char *s = matcher ? *(char **)(matcher + SESSION_AT) : 0;
    return s && *(void **)(s + SERVICES_AT) && *(void **)(s + SERVICES2_AT) ? s : 0;
}

#define MOST 1000 /* entries of one list we look at */

/* The next entry of a map from *i on, or 0. */
static struct user *next_user(const struct map *m, int *i)
{
    const uint32_t *bits = m->more_bits ? m->more_bits : m->bits;
    for (; *i < m->num && *i < m->n_bits; ++*i)
        if (bits[*i / 32] >> (*i % 32) & 1) return m->data + (*i)++;
    return 0;
}

static int map_ok(const struct map *m)
{
    return m->num >= 0 && m->num <= 100000 && m->max >= m->num && m->n_bits == m->num && (!m->num || m->data);
}

#define ID_MAX 100
/* An id as the game writes it. Only of the kind we know, and only plain characters. */
static int id_text(void **id, char out[ID_MAX + 1])
{
    struct string s = { 0 };
    *out = 0;
    if (!id || (uintptr_t)((void **)*id)[7] != found[F_ID_TEXT].at) return 0;
    ((void (*)(struct string *, void **))found[F_ID_TEXT].at)(&s, id);
    int ok = s.data && s.num > 1 && s.num <= ID_MAX + 1;
    for (int i = 0; ok && i < s.num - 1; i++) {
        uint16_t c = s.data[i];
        ok = c < 128 && c && (strchr("|_-", c) || (c >= '0' && c <= '9') || ((c | 32) >= 'a' && (c | 32) <= 'z'));
        out[i] = (char)c;
    }
    if (ok) out[s.num - 1] = 0;
    else *out = 0;
    free_string(&s);
    return ok;
}

/* Is this id in the map? 1 yes, and its entry in *found_it; 0 no; -1 we cannot tell: a map or an
 * id that is not as we know it. "Cannot tell" must never pass for "no". */
static int find_user(const struct map *m, const char *id, struct user **found_it)
{
    char is[ID_MAX + 1];
    struct user *u;
    int odd = !map_ok(m);
    *found_it = 0;
    if (!odd) for (int i = 0; (u = next_user(m, &i));) {
        if ((u->key.kind & 255) || !id_text(u->key.id, is)) odd = 1;
        else if (!strcmp(is, id)) {
            *found_it = u;
            return 1;
        }
    }
    return odd ? -1 : 0;
}

/* The same id in the other shape the game takes it in. It lives as long as the entry. */
static struct net_id net_id(const struct user *u)
{
    struct net_id n = { 0 };
    n.vtable = u->key.vtable;
    n.id = u->key.id;
    n.count = u->key.count;
    return n;
}

/* What a player who is on may do, or -1. */
static int rights(const struct user *u)
{
    struct net_id n = net_id(u);
    unsigned char mask = 0;
    return ((_Bool (*)(const char *, const struct net_id *, unsigned char *))found[F_RIGHTS].at)(current.at, &n, &mask) ? mask : -1;
}

/* Calls one of the game's three functions for an entry. The entry may go meanwhile, so we
 * count ourselves among the users of the thing it points to, as the game's own callers do. */
static void with_user(int what, char *s, const struct user *u)
{
    struct shared who = u->who;
    if (who.count) __atomic_add_fetch((int32_t *)(who.count + 8), 1, __ATOMIC_SEQ_CST);
    if (what == F_BAN) ((void (*)(char *, void *, struct shared *, _Bool))found[what].at)(s, 0, &who, 0);
    else ((void (*)(char *, struct shared *))found[what].at)(s, &who);
    if (!who.count || __atomic_sub_fetch((int32_t *)(who.count + 8), 1, __ATOMIC_SEQ_CST)) return;
    void (**end)(char *) = *(void (***)(char *))who.count;
    end[0](who.count);
    if (!__atomic_sub_fetch((int32_t *)(who.count + 12), 1, __ATOMIC_SEQ_CST)) end[2](who.count);
}

static int was_kicked(const char *s, const struct shared *who)
{
    const struct kicked *k = *(struct kicked *const *)(s + KICKED_AT);
    int32_t n = *(const int32_t *)(s + KICKED_AT + 8);
    for (int32_t i = 0; k && i < n && i < MOST; i++) if (k[i].who.thing == who->thing) return 1;
    return 0;
}

/* Writes a file in the folder in one step: a reader never sees half of one. */
static int put(const char *name, const char *data, size_t len)
{
    char to[4096], fresh[4096 + 8];
    snprintf(to, sizeof to, "%s/%s", folder, name);
    snprintf(fresh, sizeof fresh, "%s.new", to);
    int fd = open(fresh, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC | O_NOFOLLOW, 0600);
    if (fd < 0) {
        int why = errno;
        unlink(fresh); /* a link, or a file we may not write: gone, so the next try works */
        errno = why;
        return 0;
    }
    int ok = write(fd, data, len) == (ssize_t)len;
    if (close(fd)) ok = 0;
    if (ok && !rename(fresh, to)) return 1;
    unlink(fresh);
    return 0;
}

/* The list, as text: a head, then "p <rights> <id> <name>" for who is on and "b <id> <name>" for
 * who is banned, then "end". A name is the player's to choose, so it is written as the four hex
 * digits of each of its UTF-16 units. A list we do not fully understand is not written at all. */
static char list[MOST * 2 * (ID_MAX + 64 * 4 + 16) + 256];

static size_t add_users(size_t at, const struct map *m, char what)
{
    struct user *u;
    int n = 0;
    if (!map_ok(m)) return 0;
    for (int i = 0; n < MOST && (u = next_user(m, &i)); n++) {
        static const struct string no_kind;
        char id[ID_MAX + 1];
        struct string name = { 0 };
        if ((u->key.kind & 255) || !id_text(u->key.id, id) || !u->who.thing) return 0;
        if (what == 'p') at += (size_t)sprintf(list + at, "p %d %s ", rights(u), id);
        else at += (size_t)sprintf(list + at, "b %s ", id);
        ((void (*)(struct string *, void **, const struct string *))((void **)*u->who.thing)[4])(&name, u->who.thing, &no_kind);
        for (int k = 0; name.data && k < name.num - 1 && k < 64; k++) at += (size_t)sprintf(list + at, "%04x", name.data[k]);
        if (list[at - 1] == ' ') list[at++] = '-';
        list[at++] = '\n';
        free_string(&name);
    }
    return at;
}

static void write_list(const char *s)
{
    static uint64_t run, said;
    static time_t at;
    static int there = 1, failed;
    time_t now = time(0);
    size_t len = 0, head;
    if (!run) {
        struct timespec t;
        clock_gettime(CLOCK_REALTIME, &t);
        run = ((uint64_t)t.tv_sec << 30 ^ (uint64_t)t.tv_nsec) | 1;
    }
    if (s) {
        head = (size_t)sprintf(list, "v=1\nat=%lld\nrun=%016llx\ncan=%s\nlist\n", (long long)now, (unsigned long long)run, can_say ? "message" : "-");
        len = add_users(head, (const struct map *)(s + ONLINE_AT), 'p');
        if (len) len = add_users(len, (const struct map *)(s + BANNED_AT), 'b');
    }
    if (!len) {
        char path[4096];
        snprintf(path, sizeof path, "%s/status", folder);
        if (there && (!unlink(path) || errno == ENOENT)) there = 0;
        return;
    }
    len += (size_t)sprintf(list + len, "end\n");
    uint64_t sum = 14695981039346656037ull; /* FNV-1a: has anything changed? */
    for (size_t i = head; i < len; i++) sum = (sum ^ (unsigned char)list[i]) * 1099511628211ull;
    if (there && sum == said && now >= at && now - at < 10) return;
    if (put("status", list, len)) {
        there = 1;
        said = sum;
        at = now;
        failed = 0;
    } else if (!failed) {
        SAY("the player list cannot be written\n");
        failed = 1;
    }
}

struct order { char file[24]; int action; char id[ID_MAX + 1]; uint16_t text[512]; int len; time_t until; };
enum { KICK, BAN, UNBAN, ADMIN_ON, ADMIN_OFF, MESSAGE, N_ACTIONS };
static const char *const actions[N_ACTIONS] = { "kick", "ban", "unban", "admin", "unadmin", "message" };

static char unsent[128], unsent_name[64]; /* an answer still to be written */

static void send_answer(void)
{
    static int failed;
    int ok = put(unsent_name, unsent, strlen(unsent));
    if (!ok && errno == ENOENT) { /* somebody tidied the folder up */
        char path[4096];
        snprintf(path, sizeof path, "%s/results", folder);
        ok = !mkdir(path, 0700) && put(unsent_name, unsent, strlen(unsent));
    }
    if (ok) *unsent = 0;
    if (!ok && !failed) SAY("an answer cannot be written, trying on\n");
    failed = !ok;
}

/* At most one in a second, and none while another is unsent: see `players`. */
static void answer(const struct order *o, int ok, const char *code)
{
    snprintf(unsent_name, sizeof unsent_name, "results/%s.json", o->file);
    snprintf(unsent, sizeof unsent, "{\"id\":\"%s\",\"ok\":%s,\"code\":\"%s\"}\n", o->file, ok ? "true" : "false", code);
    send_answer();
}

/* The value of the line "key=..." at *s, which is then the next line; 0 if it is another. */
static char *line_of(char **s, const char *key)
{
    size_t n = strlen(key);
    char *end = strchr(*s, '\n'), *v = *s + n + 1;
    if (!end || strncmp(*s, key, n) || (*s)[n] != '=') return 0;
    *end = 0;
    *s = end + 1;
    return v;
}

/* v=1, action=, target= (an id; may be empty for a message to all), text= (a message only, four hex
 * digits a UTF-16 unit), expires= (seconds since 1970), end. In this order and nothing else. */
static int read_order(char *s, struct order *o)
{
    char *v = line_of(&s, "v"), *action = v ? line_of(&s, "action") : 0, *id = action ? line_of(&s, "target") : 0;
    if (!id || strcmp(v, "1") || strlen(id) > ID_MAX) return 0;
    for (o->action = 0; o->action < N_ACTIONS && strcmp(actions[o->action], action); o->action++) {}
    if (o->action == N_ACTIONS || (!*id && o->action != MESSAGE)) return 0;
    strcpy(o->id, id);
    if (o->action == MESSAGE) {
        char *t = line_of(&s, "text");
        size_t n = t ? strlen(t) : 0;
        if (!n || n % 4 || n / 4 >= sizeof o->text / sizeof *o->text || strspn(t, "0123456789abcdef") != n) return 0;
        for (size_t i = 0; i < n / 4; i++) {
            char u[5] = { t[4 * i], t[4 * i + 1], t[4 * i + 2], t[4 * i + 3], 0 };
            o->text[i] = (uint16_t)strtoul(u, 0, 16);
            if (o->text[i] < 32) return 0;
        }
        o->len = (int)(n / 4) + 1;
        o->text[n / 4] = 0;
    }
    char *until = line_of(&s, "expires"), *stop;
    if (!until || !*until || strspn(until, "0123456789") != strlen(until)) return 0;
    o->until = (time_t)strtoll(until, &stop, 10);
    return !strcmp(s, "end\n");
}

/* Is it a name of ours, "r_" and 16 hex digits, then `end`? */
static int our_name(const char *name, const char *end)
{
    return !strncmp(name, "r_", 2) && strspn(name + 2, "0123456789abcdef") == 16 && !strcmp(name + 18, end);
}

/* Takes the oldest request there is, so that they are done in the order they were written. It is
 * deleted before anything is done with it: an order is carried out once or not at all. One that
 * cannot be used is answered here, and the next has its turn a second later. */
static int next_order(struct order *o)
{
    char path[4096], s[4096], name[32] = "";
    struct stat st, first = { 0 };
    snprintf(path, sizeof path, "%s/requests", folder);
    DIR *d = opendir(path);
    int got = 0;
    if (!d) return 0;
    for (struct dirent *e; (e = readdir(d));) {
        if (!our_name(e->d_name, ".req") || fstatat(dirfd(d), e->d_name, &st, AT_SYMLINK_NOFOLLOW) || !S_ISREG(st.st_mode)) continue;
        if (*name && (st.st_mtim.tv_sec > first.st_mtim.tv_sec ||
                      (st.st_mtim.tv_sec == first.st_mtim.tv_sec && st.st_mtim.tv_nsec >= first.st_mtim.tv_nsec))) continue;
        first = st;
        memcpy(name, e->d_name, sizeof "r_0123456789abcdef.req");
    }
    if (*name) {
        int fd = openat(dirfd(d), name, O_RDONLY | O_CLOEXEC | O_NONBLOCK | O_NOFOLLOW);
        ssize_t len = fd < 0 ? 0 : read(fd, s, sizeof s - 1);
        if (fd >= 0) close(fd);
        if (len < 0) len = 0;
        s[len] = 0;
        int whole = strlen(s) == (size_t)len && len > 4 && !strcmp(s + len - 4, "end\n");
        time_t age = time(0) - first.st_mtime;
        /* One still being written gets 5 seconds, and those behind it wait. */
        if ((whole || age < 0 || age >= 5) && !unlinkat(dirfd(d), name, 0)) {
            memset(o, 0, sizeof *o);
            memcpy(o->file, name, 18);
            if (!whole || !read_order(s, o)) answer(o, 0, "invalid");
            else if (time(0) > o->until) answer(o, 0, "expired");
            else got = 1;
        }
    }
    closedir(d);
    return got;
}

/* Which kind matters: the ones for a player joining or leaving show nothing for a text of ours. This
 * one does, and stays longer than the others that do (seen on 5.6.1-271820). */
#define NOTICE "UI.Notification.FTUE.Tutorial.Basic.Long"

/* A notice on a player's screen, as the game shows its own. Not the chat: a player's game shows a
 * line there only from a character it knows, so ours would have to pose as a player. */
static int show(const struct order *o, char *controller)
{
    static const char name[] = NOTICE;
    uint16_t wide[sizeof name];
    uint32_t tag[2] = { 0, 0 };
    struct { void **data; uint32_t flags; } text = { 0, 0 }; /* FText */
    size_t size = (size_t)o->len * sizeof *o->text;
    for (size_t i = 0; i < sizeof name; i++) wide[i] = (unsigned char)name[i];
    ((void (*)(uint32_t *, const uint16_t *, int))found[F_FNAME].at)(tag, wide, 0 /* FNAME_Find */);
    if (!tag[0]) return 0;
    struct string s = { ((void *(*)(void *, unsigned long, unsigned))found[F_REALLOC].at)(0, size, 0), o->len, o->len };
    if (!s.data) return 0;
    memcpy(s.data, o->text, size);
    ((void (*)(void *, struct string *))found[F_TEXT].at)(&text, &s); /* takes the string over */
    free_string(&s);
    ((void (*)(char *, const uint32_t *, const void *))found[F_NOTICE].at)(controller, tag, &text);
    if (text.data) ((void (***)(void *))text.data)[0][3](text.data); /* one user less */
    return 1;
}

static char *controller_of(char *world, const struct user *u)
{
    struct net_id n = net_id(u);
    return ((char *(*)(char *, const struct net_id *))found[F_CONTROLLER].at)(world, &n);
}

/* Does what it says, or says why not. With *wait set, the player still has to be seen leaving. */
static const char *carry_out(const struct order *o, char *s, int *wait)
{
    const struct map *online = (const struct map *)(s + ONLINE_AT), *banned = (const struct map *)(s + BANNED_AT);
    struct user *u;
    if (o->action == UNBAN) {
        int is = find_user(banned, o->id, &u);
        if (is <= 0) return is ? "not_ready" : "not_banned";
        with_user(F_UNBAN, s, u);
        is = find_user(banned, o->id, &u);
        return is > 0 ? "still_listed" : is ? "unsure" : 0;
    }
    char *game = ((char *(*)(const char *))found[F_GAME].at)(current.at);
    char *world = game ? ((char *(*)(char *))found[F_WORLD].at)(game) : 0;
    if (!world) return "not_ready";
    if (o->action == MESSAGE && !can_say) return "no_chat";
    if (o->action == MESSAGE && !*o->id) {
        int on = 0, shown = 0;
        char id[ID_MAX + 1];
        if (!map_ok(online)) return "not_ready";
        for (int i = 0; (u = next_user(online, &i));) {
            if ((u->key.kind & 255) || !id_text(u->key.id, id)) continue; /* not an id we may hand on */
            char *to = controller_of(world, u);
            if (!to) continue;
            on++;
            shown += show(o, to);
        }
        return shown ? 0 : on ? "failed" : "not_connected";
    }
    int on = find_user(online, o->id, &u);
    if (on <= 0) return on ? "not_ready" : "not_connected";
    struct net_id n = net_id(u);
    char *controller = controller_of(world, u);
    if (!controller) return "not_connected"; /* and the game would not save a ban */
    if (o->action == MESSAGE) return show(o, controller) ? 0 : "failed";
    int may = rights(u);
    if (may < 0) return "failed";
    if (may & OWNER) return "owner"; /* the game itself never kicks them */
    if (o->action == KICK) {
        struct shared who = u->who; /* only to compare with */
        with_user(F_KICK, s, u);
        *wait = 1;
        return was_kicked(s, &who) ? 0 : "failed";
    }
    if (o->action == BAN) {
        with_user(F_BAN, s, u);
        *wait = 1;
        on = find_user(banned, o->id, &u);
        return on > 0 ? 0 : on ? "unsure" : "failed";
    }
    int want = o->action == ADMIN_ON ? may | ADMIN : may & ~ADMIN;
    char *state = ((char *(*)(char *, const struct net_id *))found[F_STATE].at)(world, &n);
    if (!state) return "not_connected";
    ((_Bool (*)(void *, char *, int))found[F_SET_RIGHTS].at)(0 /* it does not use this */, state, want);
    return rights(u) == want ? 0 : "failed";
}

/* Answers nobody came for, and what is left of a file we were writing. */
static void sweep(void)
{
    char path[4096];
    struct stat st;
    snprintf(path, sizeof path, "%s/results", folder);
    DIR *d = opendir(path);
    if (!d) return;
    for (struct dirent *e; (e = readdir(d));)
        if ((our_name(e->d_name, ".json") || our_name(e->d_name, ".json.new")) && !fstatat(dirfd(d), e->d_name, &st, AT_SYMLINK_NOFOLLOW) && time(0) - st.st_mtime > 600)
            unlinkat(dirfd(d), e->d_name, 0);
    closedir(d);
}

/* Each second: one order, then the list. */
static void players(void)
{
    static struct order o;
    static int waits, ticks; /* seconds left for a player to leave */
    char *s = session();
    if (*unsent) send_answer(); /* before anything new */
    else if (waits) {
        struct user *u;
        int on = s ? find_user((const struct map *)(s + ONLINE_AT), o.id, &u) : -1;
        waits--;
        if (!on) answer(&o, 1, "done");
        else if (!waits && o.action == BAN) answer(&o, 1, on < 0 ? "done" : "banned_still_on"); /* the ban itself was seen */
        else if (!waits) answer(&o, 0, on < 0 ? "unsure" : "still_on");
        if (!on) waits = 0;
    } else if (next_order(&o)) {
        int wait = 0;
        const char *no = s ? carry_out(&o, s, &wait) : "not_ready";
        if (no || !wait) answer(&o, !no, no ? no : "done");
        else waits = 6;
        s = session(); /* it may have changed the world */
    }
    write_list(s);
    if (!(ticks++ % 60)) sweep();
}

/* The parts for the players, each only called, so each must open as we know it, and use the
 * places we read. Any mismatch leaves the players alone, and nothing else. */
static int install_players(const struct image *im)
{
    static const struct { int f, n; const char *is; } opens[] = {
        { F_GAME, 7, "\x50\x48\x89\xfe\x48\x8b\x3d" },
        { F_SUBSYSTEM, 5, "\x48\x85\xf6\x0f\x84" },
        { F_MATCHER, 3, "\x48\x8b\x05" },
        { F_BANNED, 7, "\x48\x8b\xbf\x18\x07\0\0" },
        { F_KICK, 23, "\x55\x41\x57\x41\x56\x41\x55\x41\x54\x53\x48\x81\xec\xc8\0\0\0\x49\x89\xf6\x48\x89\xfb" },
        { F_BAN, 28, "\x55\x41\x57\x41\x56\x41\x55\x41\x54\x53\x48\x81\xec\xa8\0\0\0\x89\xcd\x49\x89\xd5\x49\x89\xf7\x48\x89\xfb" },
        { F_UNBAN, 19, "\x41\x57\x41\x56\x41\x55\x41\x54\x53\x48\x83\xec\x40\x49\x89\xf6\x48\x89\xfb" },
        { F_ID_TEXT, 12, "\x53\x48\x83\xec\x10\x48\x89\xfb\x80\x7e\x2c\0" },
        { F_FREE, 9, "\x53\x48\x85\xff\x74\x2e\x48\x89\xfb" },
        { F_RIGHTS, 15, "\x55\x41\x57\x41\x56\x53\x48\x83\xec\x58\x48\x85\xff\x0f\x84" },
        { F_SET_RIGHTS, 13, "\x55\x41\x56\x53\x48\x83\xec\x10\x89\xd5\x48\x89\xf3" },
        { F_STATE, 18, "\x55\x41\x57\x41\x56\x41\x55\x41\x54\x53\x50\x48\x8b\x87\xe0\x01\0\0" },
        { F_WORLD, 17, "\x48\x8b\x47\x30\x48\x85\xc0\x74\x08\x48\x8b\x80\xc0\x02\0\0\xc3" },
        { F_CONTROLLER, 21, "\x55\x41\x57\x41\x56\x41\x55\x41\x54\x53\x48\x83\xec\x18\x48\x89\xf3\x80\x7e\x18\0" },
    };
    static const struct { int f, n; const char *has; } uses[] = {
        { F_LOGIN, 7, "\x49\x81\xc4\0\x01\0\0" },         /* add r12,0x100: the game's subsystems */
        { F_BY_NAME, 7, "\x49\x8b\x9f\x48\x01\0\0" },     /* mov rbx,[r15+0x148]: who is on */
        { F_BY_NAME, 7, "\x49\x8b\x8f\x68\x01\0\0" },     /* mov rcx,[r15+0x168]: which entries are used */
        { F_BY_NAME, 7, "\x41\x8b\xbf\x70\x01\0\0" },     /* mov edi,[r15+0x170]: how many there are */
        { F_BY_NAME, 9, "\x4c\x6b\xf8\x38\x4a\x8b\x74\x3b\x20" }, /* imul r15,rax,0x38; mov rsi,[rbx+r15+0x20] */
        { F_BY_NAME, 3, "\xff\x50\x20" },                 /* call [rax+0x20]: the name */
        { F_KICK, 8, "\x48\x83\xbb\x88\x03\0\0\0" },      /* cmp qword [rbx+0x388],0 */
        { F_KICK, 8, "\x48\x83\xbb\x98\x03\0\0\0" },
        { F_KICK, 7, "\x4c\x8d\xa3\x88\x02\0\0" },        /* lea r12,[rbx+0x288]: who was kicked */
        { F_KICK, 4, "\x48\x8d\x0c\x49" },                /* lea rcx,[rcx+rcx*2]: 24 bytes each */
        { F_BAN, 7, "\x48\x8d\xab\x98\x02\0\0" },         /* lea rbp,[rbx+0x298]: who is banned */
        { F_UNBAN, 7, "\x4c\x8d\xa3\x98\x02\0\0" },       /* lea r12,[rbx+0x298] */
        { F_RIGHTS, 7, "\x0f\xb6\x80\xd0\0\0\0" },        /* movzx eax,[rax+0xd0]: a byte of rights */
    };
    for (size_t i = 0; i < sizeof opens / sizeof *opens; i++)
        if (!in_code(opens[i].f, im, 65536) || found[opens[i].f].end - found[opens[i].f].at < (size_t)opens[i].n ||
            memcmp((void *)found[opens[i].f].at, opens[i].is, (size_t)opens[i].n)) return 0;
    for (size_t i = 0; i < sizeof uses / sizeof *uses; i++)
        if (!in_code(uses[i].f, im, 65536) ||
            !memmem((void *)found[uses[i].f].at, found[uses[i].f].end - found[uses[i].f].at, uses[i].has, (size_t)uses[i].n)) return 0;

    /* Messages may be missing on their own. Both open: ...; mov rbx,rdi, and then their own way. */
    static const unsigned char text[] = { 0x55, 0x41, 0x56, 0x53, 0x48, 0x89, 0xfb, 0x8b, 0x6e, 0x08, 0x83, 0xfd, 0x01 };
    static const unsigned char notice[] = { 0x41, 0x57, 0x41, 0x56, 0x53, 0x48, 0x83, 0xec, 0x20, 0x49, 0x89, 0xd6, 0x49, 0x89, 0xf7, 0x48, 0x89, 0xfb, 0x48, 0xc7, 0x44, 0x24, 0x08 };
    static const unsigned char release[] = { 0xff, 0x50, 0x18 }; /* call [rax+0x18]: a text has one user less */
    can_say = in_code(F_TEXT, im, 4096) && in_code(F_NOTICE, im, 4096) &&
              found[F_TEXT].end - found[F_TEXT].at > sizeof text && !memcmp((void *)found[F_TEXT].at, text, sizeof text) &&
              found[F_NOTICE].end - found[F_NOTICE].at > sizeof notice && !memcmp((void *)found[F_NOTICE].at, notice, sizeof notice) &&
              memmem((void *)found[F_NOTICE].at, found[F_NOTICE].end - found[F_NOTICE].at, release, sizeof release);
    if (!can_say) SAY("note: messages to players do not work on this game build\n");
    return 1;
}

static const char *not_live; /* why a change waits for the next start */

static const char *install(const char *sym)
{
    struct image im = { 0 };
    dl_iterate_phdr(first_image, &im);
    const char *err = find_functions(sym, im.lo);
    if (err) return err;
    for (int f = 0; f < N_NEEDED; f++)
        if (!in_code(f, &im, 8192)) return "a function it needs is not where it should be";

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

    /* The one call to patch, preceded by mov rdi,rbx (the component). */
    unsigned char *call = only_call(F_COPY, F_APPLY);
    if (!call || call < (unsigned char *)found[F_COPY].at + 3 || memcmp(call - 3, "\x48\x89\xdf", 3)) return "the place to change is gone";

    stubs = MAP_FAILED;
    for (uintptr_t at = (im.code_end + 0x40000000ul) & ~0xfffful, i = 0; i < 64 && stubs == MAP_FAILED; i++, at += 0x100000)
        stubs = mmap((void *)at, 8192, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0);
    if (stubs == MAP_FAILED) return "no memory near the game's code";
    intptr_t far = (intptr_t)stubs - (intptr_t)im.code;
    if (far != (int32_t)far) { munmap(stubs, 8192); return "no memory near the game's code"; }
    write_stub(0, (uintptr_t)apply);
    write_stub(1, (uintptr_t)tick);
    write_stub(2, (uintptr_t)player_begins);
    write_stub(3, (uintptr_t)progress_begins);
    reach_loss = (float *)(stubs + 4096); /* this page stays writable */
    write_loss_stub(4, 1);
    write_loss_stub(5, 2);
    write_stub(6, (uintptr_t)buff_length);
    write_stub(7, (uintptr_t)effect_added);
    write_stub(8, (uintptr_t)spell_span);
    write_stub(9, (uintptr_t)shield_start);
    write_stub(10, (uintptr_t)spirit_start);
    write_stub(11, (uintptr_t)enchanted);
    write_stub(12, (uintptr_t)shield_hit);
    write_stub(13, (uintptr_t)hit_span);
    if (mprotect(stubs, 4096, PROT_READ | PROT_EXEC)) return "not allowed to add code";
    if (!point_at_stub(call, 0)) return "not allowed to change code";
    install_reach(&im);
    install_buffs(&im);
    install_spells(&im);
    not_live = *file || *status || *folder ? install_live(&im) : "there is no rules file to watch";
    can_players = *folder && !not_live && install_players(&im);
    if (*folder && !can_players) SAY("note: the player list, kicks and bans do not work on this game build\n");
    return 0;
}

/* The file a variable names, as a full path in `to`: the game changes folder. */
static void full_path(const char *var, char *to, size_t size)
{
    const char *name = getenv(var);
    char cwd[2048] = "";
    *to = 0;
    if (!name || !*name) return;
    if (*name != '/' && !getcwd(cwd, sizeof cwd)) name = "";
    int n = snprintf(to, size, "%s%s%s", cwd, *cwd ? "/" : "", name);
    if (!*name || n >= (int)size) {
        *to = 0;
        SAY("the path in %s cannot be used\n", var);
    }
}

/* Only for the server's own user: the list has players' ids in it. The last run's list goes. */
static int make_folders(void)
{
    static const char *const parts[] = { "", "/requests", "/results" };
    char path[4096];
    struct stat st;
    for (int i = 0; i < 3; i++) {
        snprintf(path, sizeof path, "%s%s", folder, parts[i]);
        if ((mkdir(path, 0700) && errno != EEXIST) || lstat(path, &st) || !S_ISDIR(st.st_mode)) return 0;
        if (st.st_mode & 077) chmod(path, 0700);
    }
    snprintf(path, sizeof path, "%s/status", folder);
    return !unlink(path) || errno == ENOENT;
}

__attribute__((constructor)) static void start(void)
{
    char path[4096 + 8];
    ssize_t len = readlink("/proc/self/exe", path, 4095);
    ssize_t want = sizeof EXE - 1;
    if (len < want || memcmp(path + len - want, EXE, (size_t)want)) return; /* not the game: a shell, awk, ... */
    /* We are in. The game's helper programs run from other folders, where a relative
     * path to us fails with an ld.so error line each, and they have no use for us. A
     * list with other libraries in it is not ours to change. */
    const char *pre = getenv("LD_PRELOAD");
    if (pre && !strpbrk(pre, ": ")) unsetenv("LD_PRELOAD");
    full_path("MAISERVER_DW_RULES_FILE", file, sizeof file);
    full_path("MAISERVER_DW_STATUS_FILE", status, sizeof status);
    full_path("MAISERVER_DW_PLAYERS_DIR", folder, sizeof folder);
    if (*folder && !make_folders()) {
        SAY("the folder for the player list cannot be used\n");
        *folder = 0;
    }
    if (*status) unlink(status); /* the last run's count, whatever happens from here */
    seen = stamp();
    const char *named = getenv("MAISERVER_DW_RULES_FILE");
    const char *bad = named && *named && !*file ? "cannot be found" : read_file();
    if (bad) SAY("the rules file %s\n", bad);
    else if (*file && !seen.ino) SAY("no rules file yet: %s\n", file);
    changed = bad && *file; /* keep trying */
    use_rules(!bad);
    if (!n_rules && reach == 1 && buffs == 1 && spells == 1 && !reach_unknown && !*file && !*status && !*folder) return; /* changes nothing until asked */
    memcpy(path + len, ".sym", 5);
    const char *err = install(path);
    if (err) {
        SAY("disabled: %s\n", err);
        freeze(reach_unknown || reach > 1);
        return;
    }
    SAY("ready " VERSION " on " GAME " %u\n", build);
    if (not_live) SAY("changes apply at the next start: %s\n", not_live);
    for (size_t i = 0; i < sizeof tested / sizeof *tested; i++) if (tested[i] == build) return;
    SAY("untested build %u: running, report issues at https://maiserver.com\n", build);
}
