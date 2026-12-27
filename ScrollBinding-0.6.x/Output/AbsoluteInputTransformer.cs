using System.Numerics;
using OpenTabletDriver.Plugin;
using OpenTabletDriver.Plugin.Attributes;
using OpenTabletDriver.Plugin.Output;
using OpenTabletDriver.Plugin.Platform.Display;
using OpenTabletDriver.Plugin.Platform.Pointer;
using OpenTabletDriver.Plugin.Tablet;
using ScrollBinding.Tablet;

namespace ScrollBinding.Output
{
    [PluginIgnore]
    public class AbsoluteInputTransformer : AbsoluteOutputMode
    {
        private readonly SyntheticPositionReport _stubReport = new();

        public override IAbsolutePointer? Pointer { get; set; }

        public void CopySettings(AbsoluteOutputMode outputMode)
        {
            Input = outputMode.Input;
            Output = outputMode.Output;
            AreaClipping = outputMode.AreaClipping;
            AreaLimiting = outputMode.AreaLimiting;
        }

        public void CopySettings(RelativeOutputMode outputMode, IVirtualScreen virtualScreen, TabletReference tablet)
        {
            var specs = tablet.Properties.Specifications.Digitizer;

            Input = new Area(specs.Width, specs.Height, new(specs.Width / 2, specs.Height / 2), outputMode.Rotation);
            Output = new Area(virtualScreen.Width, virtualScreen.Height, new(virtualScreen.Width / 2, virtualScreen.Height / 2), 0);
            AreaClipping = true;
            AreaLimiting = true;
        }

        public void Read(Vector2 position)
        {
            _stubReport.Position = position;
            base.Read(_stubReport);
        }
    }
}