using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Blackbox.App.Studio;

namespace Blackbox.App;

/// <summary>Zoom and drag a picture until the circle shows the part you want.</summary>
public sealed class CropWindow : Window
{
    private const double View = 340, Most = 6;
    private readonly BitmapSource _picture;
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();
    private readonly Slider _zoom = new() { Minimum = 1, Maximum = Most, Value = 1, Margin = new Thickness(0, 4, 0, 12) };
    private readonly double _fit; // the zoom at which the short side just fills the square
    private Point _from;

    public byte[]? Result { get; private set; }

    public CropWindow(BitmapSource picture)
    {
        _picture = picture;
        _fit = View / Math.Min(picture.PixelWidth, picture.PixelHeight);
        Title = "Choose your picture";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("#0E0D14");
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        Ui.DarkTitle(this);

        var image = new Image
        {
            Source = picture, Width = picture.PixelWidth, Height = picture.PixelHeight, Stretch = Stretch.Fill,
            RenderTransform = new TransformGroup { Children = { _scale, _move } },
        };
        var stage = new Canvas { Width = View, Height = View, ClipToBounds = true, Background = Brushes.Black, Cursor = Cursors.SizeAll };
        stage.Children.Add(image);
        // everything outside the circle is dimmed: that part won't be seen
        stage.Children.Add(new System.Windows.Shapes.Path
        {
            Fill = Ui.Brush("#B0000000"), IsHitTestVisible = false,
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, View, View)),
                new EllipseGeometry(new Point(View / 2, View / 2), View / 2 - 2, View / 2 - 2)),
        });

        stage.MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(stage); stage.CaptureMouse(); };
        stage.MouseLeftButtonUp += (_, _) => stage.ReleaseMouseCapture();
        stage.MouseMove += (_, e) =>
        {
            if (!stage.IsMouseCaptured) return;
            var to = e.GetPosition(stage);
            Place(_move.X + to.X - _from.X, _move.Y + to.Y - _from.Y);
            _from = to;
        };
        stage.MouseWheel += (_, e) => _zoom.Value *= e.Delta > 0 ? 1.12 : 1 / 1.12;
        _zoom.ValueChanged += (_, _) => Zoom();

        _scale.ScaleX = _scale.ScaleY = _fit;
        Place((View - picture.PixelWidth * _fit) / 2, (View - picture.PixelHeight * _fit) / 2);

        var buttons = Ui.Row(Ui.Button("Save picture", () => { Result = Avatar.Cut(_picture, Square); Close(); }, true), Ui.Button("Cancel", Close));
        Content = new Border
        {
            Padding = new Thickness(20),
            Child = Ui.Stack(stage, Ui.Label("Zoom (or use the mouse wheel). Drag the picture to move it.", 12, Ui.Dim, margin: new Thickness(0, 12, 0, 0)), _zoom, buttons),
        };
    }

    /// <summary>The part of the picture now inside the square, in its own pixels.</summary>
    internal Int32Rect Square
    {
        get
        {
            var side = Math.Clamp((int)Math.Round(View / _scale.ScaleX), 1, Math.Min(_picture.PixelWidth, _picture.PixelHeight));
            return new Int32Rect(Math.Clamp((int)Math.Round(-_move.X / _scale.ScaleX), 0, _picture.PixelWidth - side),
                Math.Clamp((int)Math.Round(-_move.Y / _scale.ScaleY), 0, _picture.PixelHeight - side), side, side);
        }
    }

    private void Zoom()
    {
        // what is in the middle stays in the middle
        var by = _fit * _zoom.Value / _scale.ScaleX;
        _scale.ScaleX = _scale.ScaleY = _fit * _zoom.Value;
        Place(View / 2 - (View / 2 - _move.X) * by, View / 2 - (View / 2 - _move.Y) * by);
    }

    // the picture always covers the whole square
    private void Place(double x, double y)
    {
        _move.X = Math.Clamp(x, Math.Min(0, View - _picture.PixelWidth * _scale.ScaleX), 0);
        _move.Y = Math.Clamp(y, Math.Min(0, View - _picture.PixelHeight * _scale.ScaleY), 0);
    }
}
