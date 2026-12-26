using System.Collections.Concurrent;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ForgePath;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static IPlayerState Player { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IMarketBoard MarketEvents { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly WindowSystem windows = new("ForgePath");
    private readonly Trainer trainer;
    private readonly MarketBoard market;
    private readonly MainWindow main;
    private readonly ConcurrentQueue<Action<Trainer>> actions = new();
    private bool initialized;
    private bool initFailed;
    private bool disposed;

    internal Configuration Config { get; }
    internal TrainerView View => trainer.View;
    internal string? InitError { get; private set; }

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        // Upgrade existing installs to automatic cross-job material crafting.
        if (Config.Version < 1)
        {
            Config.AllowOtherCrafts = true;
            Config.Version = 1;
            Save();
        }
        var game = new GameData(Data, Player);
        var vendor = new Vendor(game, Config, Client, Objects, Targets, GameGui);
        market = new MarketBoard(MarketEvents, vendor, GameGui);
        trainer = new Trainer(game, new Integrations(PluginInterface),
            vendor, market, new CraftingMenu(GameGui),
            Config, Player, Client, Objects, Condition, Commands, Log);
        main = new MainWindow(this);
        windows.AddWindow(main);
        Commands.AddHandler("/forgepath", new CommandInfo(OnCommand)
        { HelpMessage = "Open ForgePath. Options: start, pause, resume, skip, stop." });
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += Open;
        PluginInterface.UiBuilder.OpenConfigUi += Open;
        Framework.Update += Update;
    }

    internal void Enqueue(Action<Trainer> action) { if (!disposed) actions.Enqueue(action); }
    internal void Save() => PluginInterface.SavePluginConfig(Config);

    private void Update(IFramework framework)
    {
        if (disposed || initFailed) return;
        if (!initialized)
        {
            try { trainer.Initialize(); initialized = true; }
            catch (Exception ex)
            {
                Log.Error(ex, "ForgePath could not initialize game data.");
                InitError = ex.GetBaseException().Message;
                initFailed = true;
                return;
            }
        }
        while (actions.TryDequeue(out var action))
        {
            try { action(trainer); }
            catch (Exception ex)
            {
                Log.Error(ex, "ForgePath command failed.");
                try { trainer.Stop($"Command failed: {ex.GetBaseException().Message}"); }
                catch (Exception stopEx) { Log.Error(stopEx, "ForgePath could not clean up."); }
            }
        }
        trainer.Tick();
    }

    private void Open() => main.IsOpen = true;
    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": Enqueue(t => t.Start()); Open(); break;
            case "pause": Enqueue(t => t.Pause()); break;
            case "resume": Enqueue(t => t.Resume()); break;
            case "skip": Enqueue(t => t.Skip()); break;
            case "stop": Enqueue(t => t.Stop()); break;
            default: main.Toggle(); break;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Framework.Update -= Update;
        // Cleanup only operations ForgePath initiated; best effort if the game is unloading.
        if (initialized)
        {
            try { trainer.Stop("ForgePath unloaded."); }
            catch (Exception ex) { Log.Warning($"ForgePath shutdown: {ex.Message}"); }
        }
        trainer.DisposeQuotes();
        market.Dispose();
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= Open;
        PluginInterface.UiBuilder.OpenConfigUi -= Open;
        windows.RemoveAllWindows();
        Commands.RemoveHandler("/forgepath");
    }
}

