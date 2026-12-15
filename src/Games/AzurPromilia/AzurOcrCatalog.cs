using ApapNext.Core;

namespace ApapNext.Games.AzurPromilia;

public static class AzurOcrCatalog
{
    public const string KeyPopupClose = "popup_close";
    public const string KeyMailScreen = "mail_screen";
    public const string KeyDailyScreen = "daily_screen";
    public const string KeyMenuScreen = "menu_screen";
    public const string KeyClaimInclude = "claim_include";
    public const string KeyClaimExclude = "claim_exclude";

    public static OcrLexicon CreateDefaultLexicon()
    {
        var lexicon = new OcrLexicon();
        lexicon.Register("zh-CN", KeyPopupClose, "确认", "关闭", "提示");
        lexicon.Register("zh-CN", KeyMailScreen, "邮件", "一键领取");
        lexicon.Register("zh-CN", KeyDailyScreen, "每日", "活跃度");
        lexicon.Register("zh-CN", KeyMenuScreen, "菜单", "设置");
        lexicon.Register("zh-CN", KeyClaimInclude, "一键领取", "领取");
        lexicon.Register("zh-CN", KeyClaimExclude, "已领取", "不可领取", "无奖励", "全部领取完毕");
        return lexicon;
    }
}
