using ApapNext.Core;
using ApapNext.Games.AzurPromilia;
using Xunit;

namespace ApapNext.Core.Tests;

public sealed class LocaleAndTextTests
{
    [Fact]
    public void TemplateCatalog_ResolvesActiveLocale_AndFallsBackToInvariantOrDefault()
    {
        var catalog = new TemplateCatalog { ActiveLocale = "en-US" };
        var sharedImg = new TemplateImage("btn", 2, 2, new byte[16]);
        var zhImg = new TemplateImage("btn", 2, 2, new byte[16]);
        var enImg = new TemplateImage("btn", 2, 2, new byte[16]);

        catalog.Register(new TemplateEntry("icon_shared", sharedImg, Locale: "*"));
        catalog.Register(new TemplateEntry("claim_btn", zhImg, Locale: "zh-CN"));
        catalog.Register(new TemplateEntry("claim_btn", enImg, Locale: "en-US"));

        Assert.True(catalog.TryGet("icon_shared", out var gotShared));
        Assert.Equal("*", gotShared.Locale);

        Assert.True(catalog.TryGet("claim_btn", out var gotEn));
        Assert.Equal("en-US", gotEn.Locale);

        catalog.ActiveLocale = "ja-JP";
        Assert.True(catalog.TryGet("claim_btn", out var fallbackZh));
        Assert.Equal("zh-CN", fallbackZh.Locale);
    }

    [Fact]
    public void OcrLexicon_SupportsMultiLocaleJson_AndDefaultZhCn()
    {
        var lexicon = AzurOcrCatalog.CreateDefaultLexicon();
        lexicon.LoadJson("{\"locale\":\"en-US\",\"terms\":{\"claim_include\":[\"Claim All\",\"Claim\"],\"claim_exclude\":[\"Claimed\"]}}");

        lexicon.ActiveLocale = "zh-CN";
        Assert.True(ExclusiveTextMatcher.Matches("一键领取",
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimInclude),
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimExclude)));
        Assert.False(ExclusiveTextMatcher.Matches("已领取",
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimInclude),
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimExclude)));

        lexicon.ActiveLocale = "en-US";
        Assert.True(ExclusiveTextMatcher.Matches("Claim All",
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimInclude),
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimExclude)));
        Assert.False(ExclusiveTextMatcher.Matches("Claimed",
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimInclude),
            lexicon.GetTerms(AzurOcrCatalog.KeyClaimExclude)));
    }

    [Fact]
    public void UiTextCatalog_LoadsOverrides_AndFallsBackCleanly()
    {
        var ui = new UiTextCatalog();
        ui.LoadJson("zh-CN", "{\"greeting\":\"就绪\"}");
        Assert.Equal("就绪", ui.Get("greeting"));
        Assert.Equal("missing_key", ui.Get("missing_key"));
    }
}
