using IrisPanel.Core;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Каркас M0/M1: сборка и тесты должны быть зелёными без железа.</summary>
public class SmokeTests
{
    [Fact]
    public void Core_Sobran_Karkas()
    {
        Assert.Equal("M2", CoreInfo.Stage);
    }

    [Fact]
    public void Serial_Paneli_Fiksirovanniy()
    {
        // RESEARCH.md §1 (уровень TCP): serial всегда 1234567890ABCDEF.
        Assert.Equal("1234567890ABCDEF", CoreInfo.PanelSerial);
    }
}
