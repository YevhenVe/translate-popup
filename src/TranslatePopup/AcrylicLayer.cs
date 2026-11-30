using System;
using System.Numerics;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace TranslatePopup;

/// <summary>
/// The popup's background, drawn by Windows.UI.Composition in its own window under the WPF text window:
/// the card — the system host backdrop brush (the blur Windows uses for its own
/// acrylic) under a tint, clipped to an anti-aliased rounded rectangle — and a hairline border on top.
/// DWM can only round windows by 8 px, so the 16 px corners have to come from here. The window also gets a
/// rounded region (see TranslationPopup): DWM now and then drew the host backdrop square, ignoring the clip,
/// and a region is the one boundary it never draws past. The shadow lives in the WPF window instead.
/// </summary>
internal sealed class AcrylicLayer
{
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root;
    private readonly ContainerVisual _card;
    private readonly CompositionRoundedRectangleGeometry _clipGeometry;
    private readonly SpriteVisual _backdrop;
    private readonly SpriteVisual _tint;
    private readonly CompositionColorBrush _tintBrush;
    private readonly ShapeVisual _borderVisual;
    private readonly CompositionRoundedRectangleGeometry _borderGeometry;
    private readonly CompositionSpriteShape _borderShape;
    private readonly CompositionColorBrush _borderBrush;


    public AcrylicLayer(IntPtr hwnd)
    {
        Native.EnsureDispatcherQueue();
        _compositor = new Compositor();
        var interop = _compositor.As<ICompositorDesktopInterop>();
        // The window has no surface of its own (WS_EX_NOREDIRECTIONBITMAP): these visuals are all it shows.
        interop.CreateDesktopWindowTarget(hwnd, true, out var raw);
        _target = DesktopWindowTarget.FromAbi(raw);
        System.Runtime.InteropServices.Marshal.Release(raw);

        _root = _compositor.CreateContainerVisual();
        _target.Root = _root;

        // Card: backdrop + tint, each clipped to the rounded rectangle itself, not only through the container:
        // with the clip on the container alone, the host backdrop showed square corners now and then while
        // the window was dragged. (A mask brush would be sturdier, but it refuses the host backdrop as source.)
        _clipGeometry = _compositor.CreateRoundedRectangleGeometry();
        _card = _compositor.CreateContainerVisual();
        _card.Clip = _compositor.CreateGeometricClip(_clipGeometry);
        _backdrop = _compositor.CreateSpriteVisual();
        _backdrop.Brush = _compositor.CreateHostBackdropBrush();
        _backdrop.RelativeSizeAdjustment = Vector2.One;
        _backdrop.Clip = _compositor.CreateGeometricClip(_clipGeometry);
        _tintBrush = _compositor.CreateColorBrush();
        _tint = _compositor.CreateSpriteVisual();
        _tint.Brush = _tintBrush;
        _tint.Clip = _compositor.CreateGeometricClip(_clipGeometry);
        _tint.RelativeSizeAdjustment = Vector2.One;
        _card.Children.InsertAtTop(_backdrop);
        _card.Children.InsertAtTop(_tint);
        _root.Children.InsertAtTop(_card);

        // Hairline border, like Windows 11 flyouts.
        _borderGeometry = _compositor.CreateRoundedRectangleGeometry();
        _borderBrush = _compositor.CreateColorBrush();
        _borderShape = _compositor.CreateSpriteShape(_borderGeometry);
        _borderShape.StrokeBrush = _borderBrush;
        _borderVisual = _compositor.CreateShapeVisual();
        _borderVisual.Shapes.Add(_borderShape);
        _root.Children.InsertAtTop(_borderVisual);
    }

    /// <summary>Lays the card out in a window of <paramref name="width"/>×<paramref name="height"/> physical pixels.</summary>
    public void Layout(int width, int height, double scale, double padding, double radius)
    {
        var pad = (float)Math.Round(padding * scale);
        var size = new Vector2(Math.Max(0, width - 2 * pad), Math.Max(0, height - 2 * pad));
        var corner = (float)(radius * scale);
        var offset = new Vector3(pad, pad, 0);

        _root.Size = new Vector2(width, height);

        _card.Offset = offset;
        _card.Size = size;
        _clipGeometry.Size = size;
        _clipGeometry.CornerRadius = new Vector2(corner);


        var stroke = (float)Math.Max(1, Math.Round(scale));
        _borderVisual.Offset = offset;
        _borderVisual.Size = size;
        _borderShape.StrokeThickness = stroke;
        _borderGeometry.Offset = new Vector2(stroke / 2);
        _borderGeometry.Size = size - new Vector2(stroke);
        _borderGeometry.CornerRadius = new Vector2(corner - stroke / 2);
    }

    /// <param name="dark">Windows app mode.</param>
    /// <param name="translucent">"Transparency effects" is on; when off the card is solid, like system flyouts.</param>
    /// <param name="tintOpacity">How solid the tint over the blur is, 0–100 %.</param>
    public void ApplyTheme(bool dark, bool translucent, int tintOpacity)
    {
        var tint = dark ? Color.FromArgb(0, 0x2C, 0x2C, 0x2C) : Color.FromArgb(0, 0xF6, 0xF6, 0xF6);
        tint.A = translucent ? (byte)Math.Round(Math.Clamp(tintOpacity, 0, 100) * 2.55) : (byte)0xFF;
        _tintBrush.Color = tint;
        _backdrop.IsVisible = translucent;
        _borderBrush.Color = dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00);
    }

    /// <summary>Entrance: a short fade in. (No slide: the window region that rounds the card stays put.)</summary>
    public void AnimateIn()
    {
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(TranslationPopup.AnimationMs);
        _root.StartAnimation("Opacity", fade);
    }
}
