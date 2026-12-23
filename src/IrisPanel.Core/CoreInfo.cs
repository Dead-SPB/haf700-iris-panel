namespace IrisPanel.Core;

/// <summary>
/// Заглушка каркаса M0. Реальные модули появятся по этапам M1…M5:
/// Adb (транспорт), IrisFrameBuilder (0x12/0x15), CurrentTypeCodec, Carousel,
/// CircleFit, FfmpegArgs.
/// </summary>
public static class CoreInfo
{
    public const string Stage = "M2";
    public const string PanelSerial = "1234567890ABCDEF";
}
