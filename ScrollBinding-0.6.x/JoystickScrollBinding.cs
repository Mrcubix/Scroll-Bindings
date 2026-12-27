using System.Numerics;
using OpenTabletDriver;
using OpenTabletDriver.Plugin;
using OpenTabletDriver.Plugin.Attributes;
using OpenTabletDriver.Plugin.DependencyInjection;
using OpenTabletDriver.Plugin.Output;
using OpenTabletDriver.Plugin.Platform.Display;
using OpenTabletDriver.Plugin.Platform.Pointer;
using OpenTabletDriver.Plugin.Tablet;
using ScrollBinding.Extensions;
using ScrollBinding.Lib.Interfaces;
using ScrollBinding.Output;
using ITimer = OpenTabletDriver.Plugin.Timers.ITimer;

#nullable enable

namespace ScrollBinding;

[PluginName(PLUGIN_NAME)]
public sealed class JoystickScrollBinding : IStateBinding, IDisposable
{
    #region Fields

    #region Constants

    private const string PLUGIN_NAME = "Autoscroll";

    private const double INTERVAL_MILLISECONDS = 1;
    private const double INTERVAL_SECONDS = INTERVAL_MILLISECONDS / 1000;

    private const double BASE_SPEED = 12d;
    private const double INTERNAL_COEFFICIENT = 0.01;
    
    private readonly IMouseWheel Wheel = ScrollBindingBase.CurrentPlatformWheel;

    #endregion

    private ScrollBindingFilter? _filter;
    private IOutputMode? _outputMode;
    private TabletReference? _tablet;
    private ITimer? _timer;

    private AbsoluteInputTransformer _inputTransformer = new();
    private Matrix3x2 _rotationMatrix;

    private double[] _currentVelocity = [0, 0];
    private Vector2? _anchorPosition;
    private Vector2? _initiatingPosition;
    
    private uint _PenMaxPressure= 1024;
    private bool _syncCursorOnPress = true;
    private Vector2 _direction = Vector2.One;
    private double _xSpeed = BASE_SPEED;
    private double _ySpeed = BASE_SPEED;
    private double _deltaTime; // in milliseconds
    private bool _pressing;
    
    private bool _fullyinitialized;

    #endregion

    #region Properties

    [Resolved]
    public ITimer? Timer
    {
        get => _timer;
        set
        {
            _timer = value;

            if (_timer != null)
            {
                _timer.Interval = (float)INTERVAL_MILLISECONDS;
                _timer.Elapsed += IntervalElapsed;
            }
        }
    }
    
    [Resolved]
    public IAbsolutePointer? MousePointer { get; set; }

    [Resolved]
    public IVirtualScreen? VirtualScreen { get; set; }

    [Resolved]
    public IDriver? Driver { get; set; }

    [TabletReference]
    public TabletReference? Tablet
    {
        get => _tablet;
        set
        {
            _tablet = value;
            PreElementInitialize();
        }
    }

    [Property("X Sensitivity"),
     DefaultPropertyValue(0.3d),
     ToolTip("Autoscroll Binding:\n\n" +
             "The horizontal sensitivity of the drag scroll binding. Higher values will result in faster scrolling.\n" +
             "A negative value will invert the scroll direction.\n" +
             "Horizontal scrolling cannot be properly supported on Windows due to SendInput limitations.")]
    public double XSensitivity { get; set; } = 0.3d;

    [Property("Y Sensitivity"),
     DefaultPropertyValue(1d),
     ToolTip("Autoscroll Binding:\n\n" +
             "The vertical sensitivity of the drag scroll binding. Higher values will result in faster scrolling.\n" +
             "A negative value will invert the scroll direction.")]
    public double YSensitivity { get; set; } = 1d;

    [Property("Deadzone"),
     DefaultPropertyValue(30d),
     ToolTip("Autoscroll Binding:\n\n" +
             "Scrolling will not happen while the joystick is within the deadzone.\n" +
             "Unit is in tablet units, this is not pourcentage-based.")]
    public double Deadzone { get; set; } = 30d;

    [BooleanProperty("Invert X Scroll", ""),
     DefaultPropertyValue(false),
     ToolTip("Autoscroll Binding:\n\n" +
             "Inverts the horizontal scroll direction of the drag scroll binding.\n")]
    public bool InvertScrollX { get; set; }

    [BooleanProperty("Invert Y Scroll", ""),
     DefaultPropertyValue(false),
     ToolTip("Autoscroll Binding:\n\n" +
             "Inverts the vertical scroll direction of the drag scroll binding.\n")]
    public bool InvertScrollY { get; set; }

    [BooleanProperty("Freeze Cursor", ""),
     DefaultPropertyValue(true),
     ToolTip("Autoscroll Binding:\n\n" +
             "The cursor will remain at the same position while scrolling.")]
    public bool FrozenCursor { get; set; } = true;

    [BooleanProperty("Cancel Pressure", ""),
     DefaultPropertyValue(true),
     ToolTip("Autoscroll Binding:\n\n" +
             "The pressure will be canceled while scrolling.")]
    public bool CancelPressure { get; set; } = true;

    /*[BooleanProperty("Scroll when dragging", ""),
     DefaultPropertyValue(true),
     ToolTip("Autoscroll Binding:\n\n" +
             "This setting only takes effect when a pen is used.\n" +
             "Only scroll when the applied pressure is greater than the user defined threshold.\n" +
             "When enabled, this effectively prevents scrolling when hovering over the tablet.")]*/
    public bool ScrollOnDrag { get; set; } = true;

    [SliderProperty("Autoscroll Pressure Threshold", 0f, 100f, 1f),
     DefaultPropertyValue(1f),
     Unit("%"),
     ToolTip("Autoscroll Binding:\n\n" +
             "The amount of pressure required for to start scrolling.\n" +
             "A pressure threshold under 1% implies you will be scroll while hovering.")]
    public float AutoscrollPressureThreshold { get; set; }

    /*[BooleanProperty("Reset origin when hovering", ""),
     DefaultPropertyValue(true),
     ToolTip("Autoscroll Binding:\n\n" +
             "When enabled, the origin will be reset when hovering on the tablet.\n" +
             "This allows resetting the origin without releasing the Binding.\n" +
             "Only takes effect when Threshold is above 0%.")]*/
    public bool ResetOrigin { get; set; } = false;

    #endregion

    #region Methods

    #region Initialization

    private void PreElementInitialize()
    {
        if (_tablet != null && _tablet.Properties.Specifications.Pen is { } pen)
            _PenMaxPressure = pen.MaxPressure;

        if (Driver is Driver driver)
        {
            var tree = driver.InputDevices.FirstOrDefault(dev => dev.OutputMode != null && dev.Properties.Name == _tablet?.Properties.Name);

            _outputMode = tree?.OutputMode;

            if (tree == null)
                Log.Write(PLUGIN_NAME, $"Failed to find the Device Tree for '{_tablet?.Properties.Name}'.", LogLevel.Error);
            else if (tree.OutputMode == null)
                Log.Write(PLUGIN_NAME, $"Failed to find the Output Mode for '{_tablet?.Properties.Name}'.", LogLevel.Error);
        }
    }

    private void PostElementInitialize()
    {
        if (_outputMode == null || _tablet == null || VirtualScreen == null) return;

        if (_outputMode is AbsoluteOutputMode absoluteOutputMode)
            _rotationMatrix = CreateTransformationMatrix(absoluteOutputMode.Input?.Rotation ?? 0f);
        else if (_outputMode is RelativeOutputMode relativeOutputMode)
            _rotationMatrix = CreateTransformationMatrix(relativeOutputMode.Rotation);
        else
        {
            Log.Write(PLUGIN_NAME, $"Unsupported Output Mode: {_outputMode.GetType().Name}", LogLevel.Error);
            return;
        }

        _filter = _outputMode.Elements.OfType<ScrollBindingFilter>().FirstOrDefault();
        _filter?.PositionChanged += Consume;

        if (_filter == null)
            Log.Write(PLUGIN_NAME, $"Failed to find Scroll Binding Filter in the pipeline for '{_tablet?.Properties.Name}'.\n" +
                                    "Enabling 'Scroll Binding Filter' in the Filter tab is required for Drag Scrolling to work.", 
                                    LogLevel.Error, false, true);
        else if (InitializeTransformer() == false)
            Log.Write(PLUGIN_NAME, $"Failed to initialize the input transformer for '{_tablet?.Properties.Name}'.\n" +
                                    "Failed to match the tablet or acquire the virtual screen.", 
                                    LogLevel.Error, false, true);
        else
            _fullyinitialized = true;

        ScrollOnDrag = AutoscrollPressureThreshold > 0;

        _direction = new Vector2(InvertScrollX ? -1 : 1, InvertScrollY ? -1 : 1);

        // Shamelessly inspired from Mozilla Firefox's repo
        _xSpeed = Math.Max(1, BASE_SPEED * XSensitivity);
        _ySpeed = Math.Max(1, BASE_SPEED * YSensitivity);
    }

    private bool InitializeTransformer()
    {
        if (_tablet == null || VirtualScreen == null) return false;

        var hasPenPointer = false;

        _inputTransformer.Tablet = _tablet;

        if (_outputMode is AbsoluteOutputMode absOutputMode)
        {
            _inputTransformer.CopySettings(absOutputMode);
            hasPenPointer = absOutputMode.HasPenPointer();
        }
        if (_outputMode is RelativeOutputMode rltOutputMode)
        {
            _inputTransformer.CopySettings(rltOutputMode, VirtualScreen, _tablet!);
            hasPenPointer = rltOutputMode.HasPenPointer();
        }

        _inputTransformer.Pointer = MousePointer;

        // No point in syncing while using a mouse mode
        if (hasPenPointer == false)
            _syncCursorOnPress = false;

        return true;
    }

    private static Matrix3x2 CreateTransformationMatrix(float rotation)
        => Matrix3x2.CreateRotation((float)(-rotation * Math.PI / 180));

    #endregion

    #region Binding

    public void Press(TabletReference tablet, IDeviceReport report)
    {
        if (!_fullyinitialized)
            PostElementInitialize();

        // Cancel any existing velocity
        _currentVelocity = [0d, 0d];
        _pressing = true;
        
        _timer?.Start();
    }

    public void Release(TabletReference tablet, IDeviceReport report)
    {
        _pressing = false;
        _anchorPosition = null;
        _initiatingPosition = null;

        _timer?.Stop();
    }

    #endregion

    #region Position Processing

    public void Consume(object? sender, IDeviceReport report)
    {
        if (_pressing && report is IAbsolutePositionReport positionReport)
        {
            HandleReport(positionReport);

            // Anchor the cursor in place while the Binding is pressed
            if (FrozenCursor & _anchorPosition.HasValue)
                positionReport.Position = _anchorPosition.GetValueOrDefault();

            // Cancel pressure during scroll so users don't click while scrolling
            if (CancelPressure && positionReport is ITabletReport tabletReport)
                tabletReport.Pressure = 0;

            // Windows & Linux with Wayland have separate cursor for the pen & mouse.
            if (_syncCursorOnPress && _anchorPosition.HasValue)
            {
                _inputTransformer.Read(_anchorPosition.GetValueOrDefault());
                _filter?.BlockNextReport = true;
            }
        }
    }

    public void HandleReport(IAbsolutePositionReport report)
    {
        switch (report)
        {
            case ITabletReport tabletReport:
                var aboveThreshold = ((float)tabletReport.Pressure / (float)_PenMaxPressure * 100f) > AutoscrollPressureThreshold;

                if (!ScrollOnDrag || aboveThreshold)
                    Scroll(tabletReport);

                // Reset origin when hovering if threshold is above 0%
                if (ScrollOnDrag && !aboveThreshold)
                    _initiatingPosition = null;
                
                break;
            case IMouseReport mouseReport:
                Scroll(mouseReport);
                break;
            default:
                break;
        }
    }

    #endregion

    #region Scrolling

    public void Scroll(IAbsolutePositionReport positionReport)
    {
        if (_deltaTime == 0) return;

        _anchorPosition ??= new Vector2(positionReport.Position.X, positionReport.Position.Y);

        var pos = Vector2.Transform(positionReport.Position, _rotationMatrix);

        // Store the first position so we can freeze the cursor
        // The copy expires on Release
        _initiatingPosition ??= pos;

        // Skip if the position hasn't changed
        if (_initiatingPosition == pos)
            return;

        var delta = pos - _initiatingPosition;

        var minDeltaTime = Math.Min(100f, _deltaTime) / 20;

        _currentVelocity[0] = ((delta?.X ?? 0 / _xSpeed) / minDeltaTime) * INTERNAL_COEFFICIENT * _direction.X;
        _currentVelocity[1] = ((delta?.Y ?? 0 / _ySpeed) / minDeltaTime) * INTERNAL_COEFFICIENT * -_direction.Y;

        _deltaTime = 0;

        //Log.Debug("Joystick Scroll Binding", $"Velocity: X = {_currentVelocity[0]}, Y = {_currentVelocity[1]}");

        // Windows is annoying, as it will only scroll in whichever direction has the highest scroll amount.
        if (_currentVelocity[0] < -Deadzone)
            Wheel.ScrollHorizontally((int)(_currentVelocity[0] + Deadzone));
        else if (_currentVelocity[0] > Deadzone)
            Wheel.ScrollHorizontally((int)(_currentVelocity[0] - Deadzone));

        if (_currentVelocity[1] < -Deadzone)
            Wheel.ScrollVertically((int)(_currentVelocity[1] + Deadzone));
        else if (_currentVelocity[1] > Deadzone)
            Wheel.ScrollVertically((int)(_currentVelocity[1] - Deadzone));

        Wheel.Flush();
    }

    #endregion

    #region Event Handlers

    public void IntervalElapsed()
    {
        if (_timer == null) return;

        _deltaTime += (ulong)_timer.Interval;
    }

    #endregion

    #region Interfaces

    public void Dispose()
    {
        if (_timer != null)
        {
            _timer.Elapsed -= IntervalElapsed;
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }
    }

    #endregion

    #endregion
}