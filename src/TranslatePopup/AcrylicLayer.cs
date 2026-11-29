using System;
using System.Numerics;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace TranslatePopup;

/// <summary>
/// The popup's background, drawn by Windows.UI.Composition in its own window under the WPF text window:
/// a soft shadow, then the card itself — the system host backdrop brush (the blur Windows uses for its own
/// acrylic) under a tint, clipped to an anti-aliased rounded rectangle — and a hairline border on top.
/// DWM can only round windows by 8 px, so the 16 px corners have to come from here.
/// </summary>
internal sealed class AcrylicLayer
{
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root;
    private readonly LayerVisual _shadowLayer;
    private readonly ShapeVisual _shadowShape;
    private readonly CompositionRoundedRectangleGeometry _shadowGeometry;
    private readonly DropShadow _shadow;
    private readonly ContainerVisual _card;
    private readonly CompositionRoundedRectangleGeometry _clipGeometry;
    private readonly SpriteVisual _backdrop;
    private readonly SpriteVisual _tint;
    private readonly CompositionColorBrush _tintBrush;
    private readonly ShapeVisual _borderVisual;
    private readonly CompositionRoundedRectangleGeometry _borderGeometry;
    private readonly CompositionSpriteShape _borderShape;
    private readonly CompositionColorBrush _borderBrush;
    private readonly CompositionColorBrush _shadowFill;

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

        // Shadow: a LayerVisual casts it from its content's alpha, i.e. from a filled rounded rectangle.
        _shadowGeometry = _compositor.CreateRoundedRectangleGeometry();
        _shadowFill = _compositor.CreateColorBrush(Color.FromArgb(0xFF, 0, 0, 0));
        var fill = _compositor.CreateSpriteShape(_shadowGeometry);
        fill.FillBrush = _shadowFill;
        _shadowShape = _compositor.CreateShapeVisual();
        _shadowShape.Shapes.Add(fill);
        _shadow = _compositor.CreateDropShadow();
        _shadow.Color = Color.FromArgb(0xFF, 0, 0, 0);
        // Cast from the drawn shape's alpha; the default would cast from the layer's whole rectangle.
        _shadow.SourcePolicy = CompositionDropShadowSourcePolicy.InheritFromVisualContent;
        _shadowLayer = _compositor.CreateLayerVisual();
        _shadowLayer.Children.InsertAtTop(_shadowShape);
        _shadowLayer.Shadow = _shadow;
        _root.Children.InsertAtTop(_shadowLayer);

        // Card: backdrop + tint, clipped to the rounded rectangle.
        _clipGeometry = _compositor.CreateRoundedRectangleGeometry();
        _card = _compositor.CreateContainerVisual();
        _card.Clip = _compositor.CreateGeometricClip(_clipGeometry);
        _backdrop = _compositor.CreateSpriteVisual();
        _backdrop.Brush = _compositor.CreateHostBackdropBrush();
        _backdrop.RelativeSizeAdjustment = Vector2.One;
        _tintBrush = _compositor.CreateColorBrush();
        _tint = _compositor.CreateSpriteVisual();
        _tint.Brush = _tintBrush;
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

        // A LayerVisual clips everything, its shadow included, to its own bounds: give it the whole window
        // (the padding is there for the shadow) and draw the shape at the card's spot inside it.
        _shadowLayer.Offset = Vector3.Zero;
        _shadowLayer.Size = new Vector2(width, height);
        _shadowShape.Offset = offset;
        _shadowShape.Size = size;
        // Inset a little so the shadow never peeks through the anti-aliased corners.
        _shadowGeometry.Offset = new Vector2(1, 1);
        _shadowGeometry.Size = size - new Vector2(2, 2);
        _shadowGeometry.CornerRadius = new Vector2(corner);
        // Blur plus offset must stay within the padding, or the window edge cuts the shadow off.
        _shadow.BlurRadius = (float)(32 * scale);
        _shadow.Offset = new Vector3(0, (float)(4 * scale), 0);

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
    /// <param name="shadowOpacity">Shadow darkness, 0–100 %.</param>
    public void ApplyTheme(bool dark, bool translucent, int tintOpacity, int shadowOpacity)
    {
        var tint = dark ? Color.FromArgb(0, 0x2C, 0x2C, 0x2C) : Color.FromArgb(0, 0xF6, 0xF6, 0xF6);
        tint.A = translucent ? (byte)Math.Round(Math.Clamp(tintOpacity, 0, 100) * 2.55) : (byte)0xFF;
        _tintBrush.Color = tint;
        _backdrop.IsVisible = translucent;
        _borderBrush.Color = dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00);
        // DropShadow.Opacity is ignored for a shadow cast by a LayerVisual (it came out all or nothing),
        // so the strength goes on the layer itself; the shape inside is hidden under the card anyway.
        _shadow.Opacity = 1;
        _shadowLayer.Opacity = Math.Clamp(shadowOpacity, 0, 100) / 100f;
        _shadowLayer.IsVisible = shadowOpacity > 0;
    }

    /// <summary>Windows 11 flyout entrance: fade in while sliding up a few pixels.</summary>
    public void AnimateIn(double scale)
    {
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(TranslationPopup.AnimationMs);
        _root.StartAnimation("Opacity", fade);

        var ease = _compositor.CreateCubicBezierEasingFunction(new Vector2(0, 0), new Vector2(0, 1));
        var slide = _compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new Vector3(0, (float)(TranslationPopup.SlideDip * scale), 0));
        slide.InsertKeyFrame(1, Vector3.Zero, ease);
        slide.Duration = TimeSpan.FromMilliseconds(TranslationPopup.AnimationMs * 2);
        _root.StartAnimation("Offset", slide);
    }
}
