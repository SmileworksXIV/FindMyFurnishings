using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

public sealed unsafe class Plugin : IDalamudPlugin
{
    private const string Command = "/fmf";

    /// <summary>
    /// A second name for the same command. Both go to the same handler, so everything
    /// /fmf does, /fsearch does.
    /// </summary>
    private const string AliasCommand = "/fsearch";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;

    public Configuration Config { get; }

    /// <summary>Screenshot mode. Off unless /fmf demo was run this session.</summary>
    internal Demo Demo { get; } = new();

    /// <summary>Builds the stand-in copy again, after a name was changed.</summary>
    internal void RebuildDemo()
    {
        try
        {
            Demo.Build(Config, LocalPlayerName);
        }
        catch (Exception ex)
        {
            Demo.Off();
            Log.Error(ex, "[FMF] Demo names could not be built.");
            ChatGui.PrintError("[FMF] Demo names could not be built, so they are off.");
        }
    }

    /// <summary>
    /// Slot 0 of the object table is always the local player. Empty means not logged in.
    /// </summary>
    internal static string LocalBareName
    {
        get
        {
            try { return ObjectTable[0]?.Name.TextValue ?? string.Empty; }
            catch { return string.Empty; }
        }
    }

    /// <summary>
    /// The logged-in character as everything is filed: "Character Name (World)", by home
    /// world. Falls back to the bare name while the world cannot be read.
    /// </summary>
    internal static string LocalPlayerName
    {
        get
        {
            var name = LocalBareName;
            return name.Length == 0 ? name : CharacterName.With(name, LocalHomeWorld);
        }
    }

    private static string LocalHomeWorld
    {
        get
        {
            try
            {
                return ObjectTable[0] is Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc
                    ? pc.HomeWorld.Value.Name.ExtractText()
                    : string.Empty;
            }
            catch { return string.Empty; }
        }
    }

    private readonly WindowSystem windows = new("FindMyFurnishings");
    private readonly MainWindow main;
    private readonly FurnitureSheet sheet = new();
    private readonly HousingReader housing;
    private readonly InventoryScanner bags;

    private DateTime nextBagScan = DateTime.MinValue;

    /// <summary>
    /// When the housing containers are next checked.
    /// </summary>
    private DateTime nextHousingCheck = DateTime.MinValue;

    /// <summary>
    /// The last cheap reading of the watched containers, so the expensive one is only
    /// built when something has actually moved.
    /// </summary>
    private long lastBagSignature;

    /// <summary>The retainer that was open at the last check, or 0.</summary>
    private ulong lastRetainerId;

    /// <summary>The property recorded while the current housing window has been open.</summary>
    private string capturedThisSession = string.Empty;

    /// <summary>
    /// The containers as they looked at the last check. Compared on every tick so a full
    /// capture only happens when something actually moved.
    /// </summary>
    private long lastRawSignature;

    /// <summary>
    /// A reading seen once but not yet acted on. The containers are not swapped in one
    /// step when a Housing window opens, so a reading is only believed once it repeats.
    /// </summary>
    private long pendingRaw = NoReading;

    /// <summary>When the current pending reading first appeared.</summary>
    private DateTime pendingSince = DateTime.MinValue;

    private const long NoReading = long.MinValue;

    /// <summary>
    /// How long the containers must hold still before the first reading of a visit is
    /// believed. A reading caught mid-swap looks valid; the only sign is that it does not last.
    /// </summary>
    private const double FirstReadingSettle = 1.5;

    /// <summary>When the current Housing window opened, or MinValue when none is.</summary>
    private DateTime housingOpenedAt = DateTime.MinValue;

    private bool hintShown;

    /// <summary>
    /// The last line said about each property or container, so the same sentence is never
    /// printed twice running.
    /// </summary>
    private readonly Dictionary<string, string> lastSpoken = new();

    /// <summary>
    /// How long a Housing window may sit open having recorded nothing before the plugin
    /// says what to do about it.
    /// </summary>
    private const double HintSeconds = 2.0;

    /// <summary>
    /// How long to keep watching after the Housing window shuts. A move is confirmed by
    /// the server a moment after the click, and the containers stay readable briefly.
    /// </summary>
    private DateTime watchUntil = DateTime.MinValue;

    private const double GraceSeconds = 6;

    /// <summary>
    /// When the current visit's first readable tick happened. Nothing is announced until
    /// the read is whole, or the game has had SettleSeconds to make it whole.
    /// </summary>
    private DateTime visitStartedAt = DateTime.MinValue;

    private const double SettleSeconds = 2.5;

    /// <summary>
    /// Look again even though the containers have not moved. Set when a reading was put
    /// off rather than refused.
    /// </summary>
    private bool recheck;

    /// <summary>
    /// The earliest a refused or deferred reading is tried again.
    /// </summary>
    private DateTime retryNotBefore = DateTime.MinValue;

    private const double RetrySeconds = 1.0;

    /// <summary>The property whose storeroom is currently reading empty, and since when.</summary>
    private string emptyStoreKey = string.Empty;
    private DateTime emptyStoreSince = DateTime.MinValue;

    /// <summary>
    /// How long a storeroom must go on reading empty before that is believed. It reports
    /// itself loaded a moment before it is filled.
    /// </summary>
    private const double EmptyStoreroomSettle = 2.0;

    /// <summary>
    /// How long the first chat line of a visit is held back while the storeroom reads
    /// empty. Only what is said waits; the record is saved straight away.
    /// </summary>
    private const double EmptyStoreroomAnnounceWait = 5.0;


    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        Icons.Provider = Textures;
        sheet.Load(DataManager, Log);

        housing = new HousingReader(sheet, DataManager, Log);
        bags = new InventoryScanner(sheet, Log);

        // Snapshots from before version 2 were not scoped to the estate and can contain the
        // neighbours' furnishings. They cannot be separated, so they are cleared.
        if (Config.Version < 2)
        {
            var dropped = Config.Properties.Count;
            Config.Properties.Clear();
            Config.Version = 2;
            Config.Save(PluginInterface);

            if (dropped > 0)
            {
                Log.Information($"[FMF] Cleared {dropped} property snapshot(s) recorded with the " +
                                "old, unscoped reader.");

                // Said in chat, not just the log, so nobody assumes their data was lost.
                ChatGui.Print($"[FMF] Cleared {dropped} propert{(dropped == 1 ? "y" : "ies")} " +
                              "recorded by an older version that could pick up neighbouring " +
                              "estates. Visit each one again to rebuild it properly.");
            }
        }

        // A chamber is a numbered room that is not an apartment. Anything else stored as one
        // is cleared here so the address decides, and the next visit settles it.
        foreach (var stored in Config.Properties.Values)
            if (stored.Estate == EstateType.PersonalChambers
                && (stored.Key.Room <= 0 || stored.Key.IsApartment))
                stored.Estate = null;

        // A property knows which world it is on, and you can only hold property on your home
        // world, so its owner's world is filled in here.
        foreach (var stored in Config.Properties.Values)
        {
            if (string.IsNullOrWhiteSpace(stored.Owner) || CharacterName.HasWorld(stored.Owner))
                continue;

            stored.Owner = CharacterName.With(stored.Owner, housing.WorldName(stored.Key.WorldId));
        }

        // Bags, saddlebags and company membership carry no world of their own. Where the
        // properties settle a name on exactly one world, they follow it there.
        var worldsOf = Config.Properties.Values
            .Where(p => CharacterName.HasWorld(p.Owner))
            .GroupBy(p => CharacterName.Bare(p.Owner))
            .ToDictionary(g => g.Key, g => g.Select(p => p.Owner).Distinct().ToList());

        foreach (var (bare, labels) in worldsOf)
            if (labels.Count == 1) AdoptBareRecords(bare, labels[0], save: false);

        // Entries stored before the current naming rules get relabelled in place, so a
        // rename of the scheme does not require travelling to every property again.
        foreach (var stored in Config.Properties.Values)
            housing.Describe(stored);

        // Containers are re-filed from their id, since a retainer is only readable at a bell.
        foreach (var held in Config.Holdings.Values)
        {
            held.Section = InventoryScanner.SectionOf(held.Id);

            // Bags and saddlebags carry the character's name in their id. A retainer does not,
            // and waits for the next visit to a bell.
            if (string.IsNullOrWhiteSpace(held.Owner))
                held.Owner = InventoryScanner.OwnerFromId(held.Id);
        }

        // The Free Company chest is not tracked. Any record of one from an older version is
        // removed.
        var chests = Config.Holdings.Keys
                           .Where(k => k == "fc" || k.StartsWith("fc.", StringComparison.Ordinal))
                           .ToList();

        foreach (var key in chests) Config.Holdings.Remove(key);

        // Character priority was briefly a fourth "Sort by" choice. It is a tick box now.
        if (Config.SortWithin == 3)
        {
            Config.SortWithin = 0;
            Config.CharacterPriority = true;
        }

        if (Config.MigrateSort() | Config.MigrateWatched())
            Log.Information("[FMF] Remembered list now keeps each line separately.");

        Config.Save(PluginInterface);

        main = new MainWindow(this);
        windows.AddWindow(main);

        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += Toggle;
        Framework.Update += OnUpdate;

        // The close itself is an event, so the final reading is taken from it. The poll
        // cannot see a change made in the last moment before the window shuts.
        foreach (var name in HousingUi.Candidates)
            AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, name, OnHousingClosed);

        Commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Find My Furnishings. Add text to search, e.g. /fmf lamp.",
        });

        Commands.AddHandler(AliasCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Same as /fmf.",
        });
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        AddonLifecycle.UnregisterListener(OnHousingClosed);
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
        Commands.RemoveHandler(Command);
        Commands.RemoveHandler(AliasCommand);
        windows.RemoveAllWindows();

        // Static, so it would otherwise keep Dalamud's texture service alive after unload.
        Icons.Provider = null;
    }

    private void Toggle() => main.IsOpen = !main.IsOpen;

    private void OnCommand(string command, string args)
    {
        var a = args.Trim();

        switch (a.ToLowerInvariant())
        {
            case "":
                Toggle();
                return;

            case "here":
                CaptureHere(manual: true);
                return;

            case "dump":
                Dump();
                return;

            case "bags":
                ScanBags(force: true);
                return;

            case "demo":
                if (Demo.On)
                {
                    Demo.Off();
                    ChatGui.Print("[FMF] Demo names off.");
                    return;
                }

                RebuildDemo();
                if (Demo.On)
                    ChatGui.Print("[FMF] Demo names on. Character and retainer names are " +
                                  "replaced in the window only - change them under Settings. " +
                                  "Nothing is saved; /fmf demo again turns it off.");
                return;
        }

        // Anything else is treated as a search, so "/fmf oak bed" goes straight to results.
        // The text has to be handed to the window: opening it and announcing a search was
        // all this did, with the box left empty.
        main.SearchFor(a);
    }

    // ---------- automatic capture ----------

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;

        // Nothing is read while the client is between areas. Identifying a property calls a
        // game function that crashed the game mid-transition, and the containers are being
        // swapped at that moment anyway. Everything resets.
        if (Condition[ConditionFlag.BetweenAreas] || Condition[ConditionFlag.BetweenAreas51])
        {
            capturedThisSession = string.Empty;
            lastRawSignature = 0;
            pendingRaw = NoReading;
            pendingSince = DateTime.MinValue;
            visitStartedAt = DateTime.MinValue;
            recheck = false;
            retryNotBefore = DateTime.MinValue;
            lastSpoken.Clear();
            watchUntil = DateTime.MinValue;
            return;
        }

        if (now >= nextHousingCheck)
        {
            // Several times a second. The check is a raw walk of the containers, so it is cheap.
            nextHousingCheck = now.AddMilliseconds(150);
            WatchHousingWindow();

            // A raw sum of the containers is cheap enough to take several times a second. The
            // snapshot is only built when it changes.
            var bagRaw = bags.RawSignature();

            if (bagRaw != lastBagSignature)
            {
                lastBagSignature = bagRaw;
                nextBagScan = DateTime.MinValue;
            }

            // A different retainer being opened is a reason to look in its own right. The
            // check above only fires when the bags' contents change, and two retainers
            // holding the same things - two empty ones, most often - look identical to it.
            var retainerNow = InventoryScanner.ActiveRetainerId();

            if (retainerNow != lastRetainerId)
            {
                lastRetainerId = retainerNow;
                if (retainerNow != 0) nextBagScan = DateTime.MinValue;
            }
        }

        if (now >= nextBagScan)
        {
            // The signature above is what makes a change prompt; this is only the safety
            // net underneath it, for anything that changes without the slots changing.
            // Store announces on a change, so a sweep that finds nothing new is silent.
            nextBagScan = now.AddSeconds(10);

            ScanBags(force: false, announce: true);

            // A retainer that was open but not readable yet is looked at again in half a
            // second, not ten. Left to the slow sweep, one opened and closed in a few
            // seconds was never recorded and never confirmed in chat.
            if (bags.RetainerPending) nextBagScan = now.AddSeconds(0.5);
        }
    }

    /// <summary>
    /// The last reading, taken as a Housing window is torn down.
    /// 
    /// PreFinalize, because the containers are still populated while the addon is being
    /// dismantled. Several housing addons close together, so this can fire more than once;
    /// the contents check in CaptureHere makes the repeats free.
    /// </summary>
    private void OnHousingClosed(AddonEvent type, AddonArgs args)
    {
        // Leaving a property closes its windows too, and that close arrives mid-transition
        // - the one moment the ownership check is known to take the client down. The poll
        // already refuses to run there; this is the same rule for the event.
        if (Condition[ConditionFlag.BetweenAreas] || Condition[ConditionFlag.BetweenAreas51])
            return;

        // One reading now, in case the change had already landed, and the watch stays
        // alive for a few seconds in case it had not.
        watchUntil = DateTime.UtcNow.AddSeconds(GraceSeconds);

        try { CaptureHere(manual: false, announce: false, windowIsOpen: true); }
        catch (Exception ex) { Log.Error(ex, "[FMF] Failed to record on closing the Housing window."); }
    }

    private void WatchHousingWindow()
    {
        var now = DateTime.UtcNow;
        var open = HousingUi.IsOpen(GameGui, out _);

        if (open)
        {
            watchUntil = now.AddSeconds(GraceSeconds);
            if (housingOpenedAt == DateTime.MinValue) housingOpenedAt = now;

            // Opening the Housing menu and stopping there records nothing, because the
            // furnishing containers are only filled by the Furnishings window itself.
            // Silence there looked like the plugin ignoring you.
            if (!hintShown && capturedThisSession.Length == 0
                && (now - housingOpenedAt).TotalSeconds >= HintSeconds
                && Config.AnnounceCaptures)
            {
                hintShown = true;
                ChatGui.Print("[FMF] Open the Furnishings window and toggle between Placed " +
                              "and Storeroom to record this property.");
            }
        }
        else
        {
            housingOpenedAt = DateTime.MinValue;
            hintShown = false;
        }

        if (!open && now >= watchUntil)
        {
            // Shut, and the grace period is spent. Opening it next time announces afresh.
            capturedThisSession = string.Empty;
            lastRawSignature = 0;
            pendingRaw = NoReading;
            pendingSince = DateTime.MinValue;
            visitStartedAt = DateTime.MinValue;
            recheck = false;
            retryNotBefore = DateTime.MinValue;
            lastSpoken.Clear();
            return;
        }

        // Order matters. Identifying the property calls into the game; the container walk
        // only reads memory. So the cheap check runs first and gates the expensive one.
        var raw = HousingReader.RawSignature(HousingReader.IsIndoors());
        var moved = raw != lastRawSignature;

        if (!moved && capturedThisSession.Length > 0 && !recheck) return;

        // Nothing has moved, so this is a second look at a reading that was refused or put
        // off. Worth taking, but not seven times a second.
        if (!moved && now < retryNotBefore) return;

        // Act only on a reading that is the same a tick later, so containers caught mid-swap
        // are never written down or announced.
        if (raw != pendingRaw)
        {
            if (pendingSince != DateTime.MinValue)
                Log.Debug("[FMF] containers changed after " +
                          $"{(now - pendingSince).TotalMilliseconds:N0}ms; waiting again.");

            pendingRaw = raw;
            pendingSince = now;
            return;
        }

        // Arriving is the dangerous moment; decorating is not. Only the first reading of a
        // visit pays the full wait.
        if (capturedThisSession.Length == 0 &&
            (now - pendingSince).TotalSeconds < FirstReadingSettle)
            return;

        var here = HousingReader.CurrentKeyId(housingWindowOpen: true);

        // The clock runs from the first tick that could have read something, not from the
        // addon appearing, so a property that takes a moment to identify itself still gets
        // its full settling time.
        if (here.Length > 0 && visitStartedAt == DateTime.MinValue)
            visitStartedAt = now;

        if (here.Length == 0)
        {
            // Remember what we saw anyway, so an unidentifiable property is not re-asked
            // about on every single tick.
            lastRawSignature = raw;
            retryNotBefore = now.AddSeconds(RetrySeconds);
            return;
        }

        // In the grace period the window is already gone, so "this property" is only still
        // true while we have not moved. If it changed, the grace is over.
        if (!open && here != capturedThisSession)
        {
            watchUntil = DateTime.MinValue;
            capturedThisSession = string.Empty;
            lastRawSignature = 0;
            pendingRaw = NoReading;
            pendingSince = DateTime.MinValue;
            visitStartedAt = DateTime.MinValue;
            recheck = false;
            retryNotBefore = DateTime.MinValue;
            lastSpoken.Clear();
            return;
        }

        var first = here != capturedThisSession;
        lastRawSignature = raw;

        // The property only counts as announced once a reading has stored. The first read
        // after a window opens often lands before the containers have filled.
        var settled = visitStartedAt != DateTime.MinValue &&
                      now - visitStartedAt >= TimeSpan.FromSeconds(SettleSeconds);

        if (!CaptureHere(manual: false, announce: first, windowIsOpen: true, settled: settled))
        {
            retryNotBefore = now.AddSeconds(RetrySeconds);
            return;
        }

        recheck = false;
        retryNotBefore = DateTime.MinValue;
        capturedThisSession = here;
    }

    /// <summary>
    /// What this kind of property can hold, where that is less than its containers can.
    /// 
    /// A tripwire, not an inventory limit. The housing containers are shared, so a chamber
    /// can read its hall's furniture. A count that cannot be true for this property means
    /// the data is not this property's.
    /// </summary>
    private static (int Placed, int Stored) Limits(PropertySnapshot snap) => snap.Estate switch
    {
        EstateType.PersonalChambers => (RoomLimits.Slots, RoomLimits.Slots),
        EstateType.ApartmentRoom or EstateType.ApartmentBuilding
            => (RoomLimits.Slots, RoomLimits.Slots),

        // No ceiling on an estate. It reads all of its containers, so their size is the limit.
        _ => (int.MaxValue, int.MaxValue),
    };

    /// <summary>
    /// Stores a snapshot, carrying forward the name you gave the property and anything
    /// resolved on an earlier visit.
    /// </summary>
    private void Save(PropertySnapshot snap)
    {
        if (Config.Properties.TryGetValue(snap.Key.Id, out var previous))
        {
            snap.CustomName = previous.CustomName;

            // A reading taken where these could not be resolved must not blank ones that
            // were resolved before.
            if (string.IsNullOrWhiteSpace(snap.Owner)) snap.Owner = previous.Owner;
            if (string.IsNullOrWhiteSpace(snap.FreeCompany)) snap.FreeCompany = previous.FreeCompany;
        }

        Config.Properties[snap.Key.Id] = snap;
        Config.Save(PluginInterface);
    }

    /// <summary>
    /// Records the property you are standing in. Only ever called because you asked.
    /// </summary>
    public bool CaptureHere(bool manual) => CaptureHere(manual, announce: true);

    /// <param name="announce">
    /// Whether an automatic capture may say so in chat. False for the repeated reads taken
    /// while a Housing window sits open.
    /// </param>
    /// <param name="settled">
    /// False while the game may still be filling the containers. A half-read taken then is
    /// saved but not announced.
    /// </param>
    private bool CaptureHere(bool manual, bool announce, bool? windowIsOpen = null,
                             bool settled = true)
    {
        // The containers are only trustworthy for this property while the game has a housing
        // window open for it. It doubles as the access test: the game opens one only where
        // you may edit.
        var windowOpen = windowIsOpen ?? HousingUi.IsOpen(GameGui, out _);

        // A guest estate is somebody else's. With recording off, walking into one also clears
        // anything recorded about it earlier. Checked first, before the general test below.
        if (!Config.RecordSharedEstates && HousingReader.IsSharedEstate())
        {
            var id = HousingReader.CurrentKeyId(windowOpen);
            if (id.Length > 0 && Config.Properties.Remove(id)) Config.Save(PluginInterface);

            if (manual)
                ChatGui.PrintError("[FMF] This is a guest estate, and \"Record guest estates " +
                                   "for which you have housing privileges\" is off in Settings.");
            return false;
        }

        // The hall and its yard only. Private Chambers report as their own kind of
        // estate, so they are not caught by this and go on being recorded.
        if (!Config.RecordCompanyEstates
            && HousingReader.EstateHere() == EstateType.FreeCompanyEstate)
        {
            if (manual)
                ChatGui.PrintError("[FMF] This is a Free Company estate, and \"Record Free " +
                                   "Company estates for which you have housing privileges\" " +
                                   "is off in Settings.");
            return false;
        }

        if (!HousingReader.CanIndexHere(windowOpen, out var why, Config.RecordSharedEstates))
        {
            if (manual) ChatGui.PrintError($"[FMF] Not recording here: {why}.");
            return false;
        }

        if (!windowOpen)
        {
            if (manual)
                ChatGui.PrintError("[FMF] Open the Housing menu (and the Storeroom) first, " +
                                   "then run this again.");
            return false;
        }

        var snap = housing.Capture(windowOpen, Config.RecordSharedEstates);
        if (snap == null)
        {
            if (manual)
                ChatGui.PrintError("[FMF] Could not read this property. Run /fmf dump and send " +
                                   "the [FMF] lines.");
            return false;
        }

        // Asked again of the reading itself, in case the check above could not tell yet.
        if (!Config.RecordCompanyEstates && snap.Estate == EstateType.FreeCompanyEstate)
            return false;

        // The storeroom reports itself loaded a moment before it is filled. One empty read is
        // not believed; one that is still empty a couple of seconds later is.
        var readsEmptied = Config.Properties.TryGetValue(snap.Key.Id, out var before)
            && snap.StoreroomLoaded && before.StoreroomLoaded
            && snap.Pieces.Count(x => !SpotNames.IsPlaced(x.Where)) == 0
            && before.Pieces.Count(x => !SpotNames.IsPlaced(x.Where)) > 0
            && !manual;

        if (!readsEmptied)
        {
            emptyStoreKey = string.Empty;
        }
        else
        {
            var nowUtc = DateTime.UtcNow;

            if (emptyStoreKey != snap.Key.Id)
            {
                emptyStoreKey = snap.Key.Id;
                emptyStoreSince = nowUtc;
            }

            if ((nowUtc - emptyStoreSince).TotalSeconds < EmptyStoreroomSettle)
            {
                // Ask the watcher back: the containers will not change again to prompt it.
                recheck = true;
                Log.Debug($"[FMF] {snap.Address}: storeroom read back empty; waiting to see " +
                          "whether it stays that way.");
                return false;
            }

            emptyStoreKey = string.Empty;
            Log.Debug($"[FMF] {snap.Address}: storeroom has stayed empty; recording it as emptied.");
        }

        // A read that caught none of the placed containers says nothing about this house,
        // and must never replace one that did.
        if (Config.Properties.TryGetValue(snap.Key.Id, out var had)
            && !snap.PlacedLoaded && had.PlacedLoaded)
        {
            // Said only when asked for. Automatically, this is the first read landing before the
            // containers have filled, and the next tick picks them up.
            Log.Debug($"[FMF] {snap.Address}: placed containers not loaded yet; keeping the " +
                      "existing record.");

            if (manual)
                ChatGui.PrintError("[FMF] The furnishings here have not loaded. Open the Housing " +
                                   "menu and try again - the existing record has been kept.");
            return false;
        }

        var cap = Limits(snap);
        var placed = snap.Pieces.Count(x => SpotNames.IsPlaced(x.Where));
        var stored = snap.Pieces.Count - placed;

        if (placed > cap.Placed || stored > cap.Stored)
        {
            var refusal = $"The game returned {placed:N0} placed and {stored:N0} stored, but " +
                          $"this property holds at most {cap.Placed}/{cap.Stored}. That is " +
                          "another estate's contents, so nothing was recorded.";

            // Once per reading, not once per look. The watcher comes back to a refused
            // property, and the same refusal is not news the second time.
            var alreadySaid = lastSpoken.TryGetValue(snap.Key.Id, out var said) && said == refusal;

            if (manual || !alreadySaid)
            {
                lastSpoken[snap.Key.Id] = refusal;

                Log.Warning($"[FMF] Refused {placed} placed / {stored} stored at {snap.Address}; " +
                            $"{snap.Estate?.ToString() ?? "this property"} holds at most " +
                            $"{cap.Placed}/{cap.Stored}.");

                if (manual || announce) ChatGui.PrintError($"[FMF] {refusal}");
            }

            return false;
        }

        // Nothing has moved since the last read, so there is nothing to write. The visit is
        // still confirmed in chat.
        Config.Properties.TryGetValue(snap.Key.Id, out var existing);

        var unchanged = !manual && existing != null && Signature(existing) == Signature(snap);

        // Either half arriving turns a part-record into a whole one, which is worth saying
        // even though it is not the first read of the visit.
        var completed = existing != null &&
                        ((!existing.PlacedLoaded && snap.PlacedLoaded) ||
                         (!existing.StoreroomLoaded && snap.StoreroomLoaded));

        if (!unchanged) Save(snap);

        // Saved, but not this visit's reading yet. Returning false leaves the watcher
        // looking, so the tick that completes the read is the one that reports it.
        var whole = snap.PlacedLoaded && snap.StoreroomLoaded;
        if (!manual && !whole && !settled) return false;

        // The first announcement of a visit waits while the storeroom reads empty, long
        // enough for it to fill. One still empty after that really is empty.
        if (!manual && announce && snap.StoreroomLoaded && stored == 0
            && visitStartedAt != DateTime.MinValue
            && (DateTime.UtcNow - visitStartedAt).TotalSeconds < EmptyStoreroomAnnounceWait)
        {
            recheck = true;
            return false;
        }

        // A typed command always answers; the automatic one can be silenced, and the
        // repeated reads taken while the window sits open never speak at all - announce is
        // only true for the first successful read after the window opened.
        if (manual || ((announce || completed) && Config.AnnounceCaptures))
            Say(snap.Key.Id, ChatName(snap), Describe(snap), manual);

        return true;
    }

    /// <summary>
    /// What a property is called in the chat confirmation. An owned estate gets its address
    /// there, because a line in chat stands alone.
    /// </summary>
    private static string ChatName(PropertySnapshot snap)
    {
        if (snap.Estate != EstateType.PersonalEstate || !string.IsNullOrWhiteSpace(snap.CustomName))
            return snap.Label;

        var address = snap.Address.Replace(" (yard)", string.Empty, StringComparison.Ordinal);

        return address.Length == 0
            ? snap.Label
            : snap.Label.Replace("(Owned)", $"(Owned - {address})", StringComparison.Ordinal);
    }

    /// <summary>
    /// A cheap value that changes when a property's contents do. Order-independent: the
    /// game does not hand the slots back in the same order twice.
    /// </summary>
    private static long Signature(PropertySnapshot snap) => Signature(snap.Pieces);

    private static long Signature(List<Piece> pieces)
    {
        long sig = pieces.Count;

        foreach (var p in pieces)
            sig += p.ItemId * 31L + (long)p.Where * 7L + p.Quantity + p.Stain;

        return sig;
    }

    private void ScanBags(bool force) => ScanBags(force, announce: true);

    /// <summary>
    /// Files this character's retainers under their name. The retainer list belongs to the
    /// logged-in character, so every name on it is theirs. Once per character per session.
    /// </summary>
    private void ClaimRetainers(string who)
    {
        if (who == claimedRetainersFor) return;

        try
        {
            var manager = RetainerManager.Instance();
            if (manager == null) return;

            var changed = false;
            var count = manager->GetRetainerCount();

            // The list is empty until the game has sent it, which is not at login. Wait for it
            // before marking the character done.
            if (count == 0) return;
            claimedRetainersFor = who;

            for (uint i = 0; i < count; i++)
            {
                var retainer = manager->GetRetainerBySortedIndex(i);
                if (retainer == null) continue;

                // A record stored under the retainer's name alone, from before the key
                // included its owner. This character has a retainer of that name, so it
                // is moved under the full key; one already there is newer and is kept.
                var name = retainer->NameString;

                if (!Config.Holdings.Remove($"retainer.{name}", out var held)) continue;

                held.Id = InventoryScanner.RetainerId(name, who);
                held.Owner = who;
                Config.Holdings.TryAdd(held.Id, held);
                changed = true;
            }

            if (changed)
            {
                Log.Information($"[FMF] Filed {who}'s retainers under their name.");
                Config.Save(PluginInterface);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[FMF] Failed to read the retainer list.");
        }
    }

    private string claimedRetainersFor = string.Empty;

    /// <summary>
    /// Moves everything recorded under a bare name to that name with its world, once the
    /// world is known.
    /// </summary>
    private void AdoptBareRecords(string bare, string label, bool save)
    {
        if (bare.Length == 0 || bare == label) return;

        var changed = false;

        foreach (var p in Config.Properties.Values)
        {
            if (p.Owner != bare) continue;
            p.Owner = label;
            changed = true;
        }

        foreach (var held in Config.Holdings.Values.Where(h => h.Owner == bare).ToList())
        {
            held.Owner = label;
            changed = true;

            // Bags and saddlebags are keyed by their owner, so the key moves too. A
            // retainer is keyed by its own name and only changes hands.
            foreach (var (prefix, thing) in new[] { ("bags.", "inventory"), ("saddle.", "saddlebag") })
            {
                if (held.Id != prefix + bare) continue;

                Config.Holdings.Remove(held.Id);
                held.Id = prefix + label;
                held.DisplayName = CharacterName.Owns(label, thing);

                // A record already made under the full name is the newer one; keep it.
                Config.Holdings.TryAdd(held.Id, held);
            }
        }

        if (Config.CompanyOf.Remove(bare, out var company))
        {
            Config.CompanyOf.TryAdd(label, company);
            changed = true;
        }

        if (!changed) return;

        Log.Information($"[FMF] Records for \"{bare}\" are now filed under \"{label}\".");
        if (save) Config.Save(PluginInterface);
    }

    private static string Held(int n) => $"{n:N0} furnishing{(n == 1 ? "" : "s")}";

    private void ScanBags(bool force, bool announce)
    {
        var who = LocalPlayerName;
        if (string.IsNullOrEmpty(who)) return;

        // Anything still filed under this character's bare name is theirs, now that the
        // world is known.
        if (CharacterName.HasWorld(who)) AdoptBareRecords(LocalBareName, who, save: true);

        ClaimRetainers(who);

        // Which company this character is in, so the window can file the hall under
        // everyone who belongs to it.
        var company = HousingReader.FreeCompanyName();
        if (company.Length > 0 &&
            (!Config.CompanyOf.TryGetValue(who, out var known) || known != company))
        {
            Config.CompanyOf[who] = company;
            Config.Save(PluginInterface);
        }

        Store(bags.Bag(who), announce);
        Store(bags.Saddlebag(who), announce);
        Store(bags.Retainer(who), announce);

        if (force)
            ChatGui.Print($"[FMF] Scanned bags, saddlebag and retainers - " +
                          $"{Held(Config.Holdings.Values.Sum(h => h.Pieces.Count))} held.");
    }

    /// <summary>
    /// What was recorded, with both counts, so the message can be checked against the
    /// game's own placed and stored figures.
    /// </summary>
    private static string Describe(PropertySnapshot snap)
    {
        var placed = snap.Pieces.Count(x => SpotNames.IsPlaced(x.Where));
        var stored = snap.Pieces.Count - placed;

        var parts = new List<string>();

        parts.Add(snap.PlacedLoaded
            ? $"{placed:N0} placed"
            : "placed furnishings NOT loaded");

        parts.Add(snap.StoreroomLoaded
            ? $"{stored:N0} stored"
            : "storeroom NOT loaded");

        var line = string.Join(", ", parts) + ".";

        // Both of these can only ever be read while a Housing window is open, because that
        // is the only state a capture happens in. Telling you to open one was wrong every
        // time it appeared; what is actually missing is a look at the other tab.
        if (!snap.PlacedLoaded || !snap.StoreroomLoaded)
            line += " Open Housing >> Furnishings and toggle between Placed and Storeroom " +
                    "to record the rest.";

        return line;
    }

    /// <summary>
    /// Stores a container snapshot, and says so when its contents changed. Containers are
    /// rescanned every few seconds, so only a change is announced.
    /// </summary>
    private void Store(HoldingSnapshot? snap, bool announce = true)
    {
        if (snap == null) return;

        var changed = !Config.Holdings.TryGetValue(snap.Id, out var had)
                      || Signature(had.Pieces) != Signature(snap.Pieces);

        if (!changed)
        {
            // Nothing moved, so nothing is written. Saving serialises the whole index.
            had!.TakenUtc = snap.TakenUtc;
            return;
        }

        Config.Holdings[snap.Id] = snap;
        Config.Save(PluginInterface);

        if (!announce || !Config.AnnounceCaptures) return;

        var n = snap.Pieces.Count;
        // "0 furnishings recorded" reads like the read failed. It did not - there simply
        // were none, which is a different and much less alarming thing to be told.
        Say(snap.Id, snap.DisplayName, n == 0
            ? "checked, no furnishings in it."
            : $"{n:N0} furnishing{(n == 1 ? "" : "s")} recorded.", force: false);
    }

    /// <summary>
    /// Prints a line, unless it is word for word the last line printed about the same
    /// thing. A typed command always answers.
    /// </summary>
    private void Say(string key, string subject, string line, bool force)
    {
        if (!force && lastSpoken.TryGetValue(key, out var said) && said == line) return;

        lastSpoken[key] = line;
        ChatGui.Print($"[FMF] {subject}: {line}");
    }

    // ---------- diagnostics ----------

    /// <summary>
    /// Writes what the plugin can see to the log, so a mapping that comes out wrong can be
    /// checked against the room you are standing in rather than guessed at.
    /// </summary>
    private void Dump()
    {
        // First, and not behind the housing check below: a search can be asked about from
        // anywhere.
        main.DumpSearch(Log, LocalPlayerName);

        var mgr = HousingManager.Instance();
        if (mgr == null)
        {
            ChatGui.PrintError("[FMF] No housing manager - are you in a housing zone?");
            return;
        }

        Log.Information("[FMF] ---- dump ----");
        Log.Information($"[FMF] inside={mgr->IsInside()} outside={mgr->IsOutside()} " +
                        $"permissions={mgr->HasHousePermissions()}");
        Log.Information($"[FMF] indexable here: " +
                        $"{HousingReader.CanIndexHere(HousingUi.IsOpen(GameGui, out _), out var verdict)} " +
                        $"({verdict})");

        var housingOpen = HousingUi.IsOpen(GameGui, out var openAddon);
        Log.Information($"[FMF] housing window open: {housingOpen}" +
                        (housingOpen ? $" ({openAddon})" : string.Empty));

        foreach (var name in HousingUi.Diagnostics)
        {
            var ptr = GameGui.GetAddonByName(name);
            if (ptr != nint.Zero)
                Log.Information($"[FMF]   addon present: {name}");
        }
        Log.Information($"[FMF] ward={mgr->GetCurrentWard()} plot={mgr->GetCurrentPlot()} " +
                        $"room={mgr->GetCurrentRoom()} division={mgr->GetCurrentDivision()}");

        var fm = mgr->GetFurnitureManager();
        if (fm == null)
        {
            Log.Information("[FMF] furniture manager: null");
        }
        else
        {
            var indoors = mgr->IsInside();
            var slots = fm->FurnitureMemory;
            var shown = 0;

            for (var i = 0; i < slots.Length - 1 && shown < 25; i++)
            {
                var f = slots[i];
                if (f.Id == 0) continue;

                var itemId = sheet.ItemIdForPlaced(f.Id, indoors);
                if (itemId == 0)
                    Log.Information($"[FMF]   slot {i}: rawId={f.Id} UNRESOLVED " +
                                    sheet.ExplainPlaced(f.Id, indoors));
                else
                    Log.Information($"[FMF]   slot {i}: rawId={f.Id} -> item={itemId} " +
                                    $"\"{sheet.NameOf(itemId)}\" stain={f.Stain}");
                shown++;
            }

            Log.Information($"[FMF] furniture slots={slots.Length}, first {shown} non-empty shown.");
        }

        var inv = InventoryManager.Instance();
        if (inv != null)
        {
            // Every housing container, by walking the whole enum.
            var quiet = new List<string>();

            foreach (var t in Enum.GetValues<InventoryType>())
            {
                var name = t.ToString();
                if (!name.StartsWith("Housing", StringComparison.Ordinal)) continue;

                var c = inv->GetInventoryContainer(t);
                if (c == null) { quiet.Add($"{name}=null"); continue; }
                if (!c->IsLoaded) { quiet.Add($"{name}=unloaded"); continue; }

                var used = 0;
                for (var i = 0; i < c->Size; i++)
                {
                    var slot = c->GetInventorySlot(i);
                    if (slot != null && slot->ItemId != 0) used++;
                }

                Log.Information($"[FMF] {name}: LOADED size={c->Size} used={used}");
            }

            Log.Information($"[FMF] not loaded: {string.Join(", ", quiet)}");
        }

        // One shared code path with detection, so the diagnosis describes the read the
        // plugin actually performs rather than a parallel one that might behave differently.
        var houseId = HousingManager.Instance() == null
            ? 0UL
            : HousingManager.Instance()->GetCurrentHouseId().Id;

        var estate = HousingReader.EstateOf(houseId, out var how);
        Log.Information($"[FMF] current houseId={houseId}");
        Log.Information($"[FMF] estate type: {estate?.ToString() ?? "unresolved"} ({how})");

        try
        {
            var telepo = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance();
            var list = telepo == null ? null : telepo->UpdateAetheryteList();

            if (list == null || list->First == null || list->Last == null || list->Last < list->First)
            {
                Log.Information("[FMF] teleport list unavailable.");
            }
            else
            {
                var count = (int)(list->Last - list->First);
                var shown = 0;

                // Only entries the game has filled in. An unpopulated list is pages of
                // 0xFF, which is noise, not evidence.
                for (var i = 0; i < count && shown < 30; i++)
                {
                    var e = list->First + i;
                    if (e->HouseId.Id == ulong.MaxValue || (byte)e->EstateType == 0xFF) continue;

                    Log.Information($"[FMF]   telepo: estate={e->EstateType} ward={e->Ward} " +
                                    $"plot={e->Plot} sub={e->SubIndex} houseId={e->HouseId.Id} " +
                                    $"{(e->HouseId.Id == houseId ? "<== THIS ONE" : string.Empty)}");
                    shown++;
                }

                Log.Information($"[FMF] teleport entries={count}, filled and shown={shown}.");
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"[FMF] teleport list unreadable: {ex.Message}");
        }

        ChatGui.Print("[FMF] Dump written to the log - open /xllog and copy the [FMF] lines.");
    }
}
