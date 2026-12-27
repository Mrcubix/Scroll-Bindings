using System.Numerics;
using OpenTabletDriver.Plugin.Tablet;

namespace ScrollBinding.Tablet
{
    public class SyntheticPositionReport : IAbsolutePositionReport
    {
        public Vector2 Position { get; set; }
        public byte[] Raw { get; set; } = [];
    }
}