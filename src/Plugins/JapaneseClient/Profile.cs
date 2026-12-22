using Apap.Games.AzurPromilia;

namespace Apap.Plugins.JapaneseClient;

public static partial class JapaneseClient
{
    public static Settings Defaults(Settings current) => current with
    {
        GameLocale = Locale, OcrEngine = "onnx", GameExe = "", AutoRestart = false,
        Device = current.Device with { ProcessName = "AzurPromiliaJP", WindowId = 0 }
    };
}
