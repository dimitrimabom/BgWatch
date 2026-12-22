using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class UpdateDialogTests
{
    [Fact]
    public void CleanNotes_Empty_GivesEmpty() => Assert.Equal("", UpdateDialog.CleanNotes(null));

    [Fact]
    public void CleanNotes_RemovesMarkdownMarks()
    {
        var r = UpdateDialog.CleanNotes("## Titre\n- **Gras** et `code`\n- [lien](https://x.y/z)");
        Assert.Equal("Titre\r\n· Gras et code\r\n· lien", r);
    }

    [Fact]
    public void CleanNotes_PlainLines_StayAsTheyAre() =>
        Assert.Equal("Une ligne.\r\nDeux.", UpdateDialog.CleanNotes("Une ligne.\nDeux."));

    [Fact]
    public void CleanNotes_LongText_IsCut()
    {
        var r = UpdateDialog.CleanNotes(new string('a', 6000));
        Assert.True(r.Length <= 4001);
        Assert.EndsWith("…", r);
    }

    [Fact]
    public void AutoUpdate_IsOffByDefault() => Assert.False(new Settings().AutoUpdate);
}
