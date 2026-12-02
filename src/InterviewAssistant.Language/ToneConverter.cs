using System.Text;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Language;

/// <summary>Converts tone-marked Pinyin syllables (e.g. "lǜ") to tone numbers ("lü4") or toneless ("lü").</summary>
public static class ToneConverter
{
    private const char Macron = '̄', Acute = '́', Caron = '̌', Grave = '̀';

    /// <summary>Returns the tone 1-4, or 5 for the neutral tone.</summary>
    public static int GetTone(string syllable)
    {
        foreach (var c in syllable.Normalize(NormalizationForm.FormD))
        {
            switch (c)
            {
                case Macron: return 1;
                case Acute: return 2;
                case Caron: return 3;
                case Grave: return 4;
            }
        }
        return 5;
    }

    public static string StripTone(string syllable)
    {
        var decomposed = syllable.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (c is Macron or Acute or Caron or Grave) continue;
            sb.Append(c); // keeps U+0308 so ü survives
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static string Format(string toneMarkedSyllable, PinyinFormat format) => format switch
    {
        PinyinFormat.ToneNumbers => StripTone(toneMarkedSyllable) + GetTone(toneMarkedSyllable).ToString(System.Globalization.CultureInfo.InvariantCulture),
        PinyinFormat.NoTones => StripTone(toneMarkedSyllable),
        _ => toneMarkedSyllable.Normalize(NormalizationForm.FormC),
    };
}
