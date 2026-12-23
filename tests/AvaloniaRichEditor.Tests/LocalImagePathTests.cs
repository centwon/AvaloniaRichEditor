using System;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Which file a <c>file:</c> picture of an HTML document may name: one on this machine, never one on a
/// network share, however the address is written.</summary>
public class LocalImagePathTests
{
    [Theory]
    [InlineData("file://server/share/x.png")]
    [InlineData("file:////server/share/x.png")]
    [InlineData("file:///%2Fserver/share/x.png")]
    [InlineData("file:///%5Cserver/share/x.png")]
    [InlineData("file:///%5C%5Cserver/share/x.png")]
    [InlineData("file:///%2F%3F/UNC/server/share/x.png")]
    [InlineData("file:///%5C%5C.%5CUNC%5Cserver/share/x.png")]
    [InlineData("ms-clipboard-file:///%2Fserver/share/x.png")]
    public void ANetworkPath_IsRefused(string src)
    {
        if (!OperatingSystem.IsWindows()) return; // "//server" is an ordinary local path elsewhere
        Assert.Null(HtmlDocumentFormatter.LocalImagePath(src));
    }

    [Theory]
    [InlineData("file:///C:/Users/me/x.png", @"C:\Users\me\x.png")]
    [InlineData("file:///C:/a%20b/%ED%95%9C.png", @"C:\a b\한.png")]
    [InlineData("ms-clipboard-file:///C:/Users/me/x.png", @"C:\Users\me\x.png")]
    public void ALocalPath_IsKept(string src, string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(path, HtmlDocumentFormatter.LocalImagePath(src));
    }
}
