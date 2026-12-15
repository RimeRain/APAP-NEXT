using ApapNext.Core;

namespace ApapNext.Games.AzurPromilia;

public readonly record struct NormalizedRoi(double X, double Y, double W, double H)
{
    public PixelRect ToClientRect(int clientWidth, int clientHeight) =>
        CoordinateMap.NormalizedRoiToClient(X, Y, W, H, clientWidth, clientHeight);
}

public static class AzurScreens
{
    public const string World = "World";
    public const string BigMap = "BigMap";
    public const string MainMenu = "MainMenu";
    public const string Mail = "Mail";
    public const string DailyTasks = "DailyTasks";
    public const string Popup = "Popup";
    public const string Loading = "Loading";
    public const string Unknown = "Unknown";

    public static ScreenGraph BuildDefaultGraph()
    {
        var g = new ScreenGraph();
        g.AddTransition(new ScreenTransition("world_to_bigmap", World, BigMap, Cost: 1.0));
        g.AddTransition(new ScreenTransition("bigmap_to_world", BigMap, World, Cost: 1.0));
        g.AddTransition(new ScreenTransition("world_to_menu", World, MainMenu, Cost: 1.0));
        g.AddTransition(new ScreenTransition("menu_to_world", MainMenu, World, Cost: 1.0));
        g.AddTransition(new ScreenTransition("menu_to_mail", MainMenu, Mail, Cost: 1.2));
        g.AddTransition(new ScreenTransition("mail_to_menu", Mail, MainMenu, Cost: 1.0));
        g.AddTransition(new ScreenTransition("world_to_daily", World, DailyTasks, Cost: 1.2));
        g.AddTransition(new ScreenTransition("menu_to_daily", MainMenu, DailyTasks, Cost: 1.5));
        g.AddTransition(new ScreenTransition("daily_to_world", DailyTasks, World, Cost: 1.0));
        g.AddTransition(new ScreenTransition("popup_dismiss", Popup, World, Cost: 0.8));
        return g;
    }
}

public static class AzurHudLayout
{
    public static readonly NormalizedRoi Minimap = new(0.02, 0.03, 0.14, 0.22);
    public static readonly NormalizedRoi PlayerHpBar = new(0.36, 0.89, 0.28, 0.035);
    public static readonly NormalizedRoi SkillBar = new(0.72, 0.78, 0.25, 0.18);
    public static readonly NormalizedRoi InteractPrompt = new(0.58, 0.45, 0.18, 0.12);
    public static readonly NormalizedRoi CenterPopup = new(0.28, 0.25, 0.44, 0.50);
}
