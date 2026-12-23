using System;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Номер версии в заголовке окна и в подсказке иконки (просьба человека 23.12: «хочу, чтобы вместо
/// просто "IRIS Panel" было IRIS Panel и номер версии»). Номер берётся из самой сборки, которую
/// публикует `tools/publish.ps1`; для сборки из исходников числа нет — и придумывать его нельзя.
/// </summary>
public class VersionInfoTests
{
    [Theory]
    [InlineData(0, 0, 48, 0, "0.0.48")]
    [InlineData(0, 0, 49, 3, "0.0.49")]
    [InlineData(1, 2, 3, 0, "1.2.3")]
    [InlineData(0, 0, 0, 0, "dev")]
    public void Метка_версии_без_ревизии(int a, int b, int c, int d, string want)
        => Assert.Equal(want, VersionInfo.LabelOf(new Version(a, b, c, d)));

    [Fact]
    public void Пустая_версия_это_dev_а_не_ноль_ноль_ноль()
        => Assert.Equal("dev", VersionInfo.LabelOf(null));

    [Fact]
    public void Значок_для_подписей_с_буквой_v_а_dev_без_неё()
    {
        if (VersionInfo.Label == "dev")
            Assert.Equal("dev", VersionInfo.Badge);
        else
            Assert.Equal("v" + VersionInfo.Label, VersionInfo.Badge);
    }
}
