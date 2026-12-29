using System;
using System.Collections.Generic;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// "ko-KR", the name of a culture, was looked for as it stands, not found, and everything was in English.
// Language is process-global state, so every test restores it.
public class LocalizationRegionTests
{
    private static void With(string language, Action check)
    {
        var saved = RichEditorLocalization.Language;
        try
        {
            RichEditorLocalization.Language = language;
            Assert.Equal(language, RichEditorLocalization.Language); // what was set, not what it was found under
            check();
        }
        finally { RichEditorLocalization.Language = saved; }
    }

    [Theory]
    [InlineData("ko-KR", "복사")]
    [InlineData("ko_KR", "복사")]
    [InlineData("KO-kr", "복사")]
    [InlineData("es-419", "Copiar")]
    [InlineData("en-US", "Copy")]
    [InlineData("fr-FR", "Copy")] // no French either
    [InlineData("kok-IN", "Copy")] // Konkani is not Korean
    [InlineData("-", "Copy")]
    public void ARegion_UsesItsLanguage(string language, string copy)
        => With(language, () => Assert.Equal(copy, RichEditorLocalization.GetString("Copy")));

    // The name as registered comes first; what it does not have comes from its language, then from English.
    [Fact]
    public void ANameRegisteredWithItsRegion_Wins()
    {
        RichEditorLocalization.Register("zz", new Dictionary<string, string> { ["Copy"] = "zz copy", ["Paste"] = "zz paste" });
        RichEditorLocalization.Register("zz-Hant-TW", new Dictionary<string, string> { ["Copy"] = "TW copy" });
        With("zz-Hant-TW", () =>
        {
            Assert.Equal("TW copy", RichEditorLocalization.GetString("Copy"));
            Assert.Equal("zz paste", RichEditorLocalization.GetString("Paste"));
            Assert.Equal("Cut", RichEditorLocalization.GetString("Cut"));
        });
        With("zz-Hant-HK", () => Assert.Equal("zz copy", RichEditorLocalization.GetString("Copy")));
        With("zz", () => Assert.Equal("zz copy", RichEditorLocalization.GetString("Copy")));
    }

    // Strings registered for the language while a region of it is shown reach what is on screen.
    [Fact]
    public void RegisteringTheLanguage_IsAnnouncedToItsRegion()
        => With("zy-ZY", () =>
        {
            int raised = 0;
            void Handler(object? s, EventArgs e) => raised++;
            RichEditorLocalization.LanguageChanged += Handler;
            try
            {
                RichEditorLocalization.Register("zy", new Dictionary<string, string> { ["Copy"] = "zy copy" });
                Assert.Equal(1, raised);
                RichEditorLocalization.Register("zy-ZZ", new Dictionary<string, string> { ["Copy"] = "other" });
                RichEditorLocalization.Register("z", new Dictionary<string, string> { ["Copy"] = "other" });
                Assert.Equal(1, raised);
            }
            finally { RichEditorLocalization.LanguageChanged -= Handler; }
            Assert.Equal("zy copy", RichEditorLocalization.GetString("Copy"));
        });
}
