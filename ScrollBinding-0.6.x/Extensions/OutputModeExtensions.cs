using OpenTabletDriver.Plugin.Output;
using OpenTabletDriver.Plugin.Platform.Pointer;

namespace ScrollBinding.Extensions
{
    public static class OutputModeExtensions
    {
        public static bool HasPenPointer(this AbsoluteOutputMode outputMode)
            => outputMode.Pointer is IPressureHandler;

        public static bool HasPenPointer(this RelativeOutputMode outputMode)
            => outputMode.Pointer is IPressureHandler;
    }
}