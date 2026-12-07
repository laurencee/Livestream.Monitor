using System;
using System.Globalization;

namespace ExternalAPIs;

public sealed record StreamLanguage(string Code, string Name)
{
    public static StreamLanguage[] FromCodes(string codes) => Array.ConvertAll(codes.Split(' '), code => new StreamLanguage(code, NameForCode(code)));

    private static string NameForCode(string code) => code switch
    {
        "asl" => "American Sign Language",
        "other" => "Other",
        "tl" => "Tagalog",
        "zh-hk" => "Chinese (Hong Kong)",
        _ => CultureInfo.GetCultureInfo(code).EnglishName,
    };
}
