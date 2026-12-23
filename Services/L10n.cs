namespace WifiPrinterGuard.Services;

public static class L10n
{
#if ENGLISH_DEFAULT
    public static bool IsEnglish => true;
#else
    public static bool IsEnglish => false;
#endif

    public static string T(string id, string en) => IsEnglish ? en : id;
}
