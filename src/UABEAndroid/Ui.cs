using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace UABEAndroid
{
    // cores e componentes comuns
    public static class Ui
    {
        public static readonly Color AccentColor = Color.Parse("#6C8CFF");

        public static readonly IBrush Background = Brush.Parse("#0F1320");
        public static readonly IBrush Surface = Brush.Parse("#181E30");
        public static readonly IBrush SurfaceAlt = Brush.Parse("#1D2438");
        public static readonly IBrush Raised = Brush.Parse("#273049");
        public static readonly IBrush Line = Brush.Parse("#2C3551");
        public static readonly IBrush Accent = new SolidColorBrush(AccentColor);
        public static readonly IBrush AccentPressed = Brush.Parse("#516FD9");
        public static readonly IBrush Foreground = Brush.Parse("#EDF0FA");
        public static readonly IBrush Muted = Brush.Parse("#98A2C3");

        public static TextBlock Text(string text, double size = 15, bool bold = false, IBrush? color = null) => new TextBlock
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = color ?? Foreground
        };

        public static TextBlock OneLine(string text, double size = 15, IBrush? color = null) => new TextBlock
        {
            Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = color ?? Foreground
        };

        public static Button Button(string text, bool primary = false)
        {
            Button button = new Button
            {
                Content = text, MinHeight = 48, MinWidth = 48, CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 8), FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = primary ? Accent : Raised,
                Foreground = Foreground
            };
            // o tema Fluent troca as cores ao tocar; mantemos a paleta
            button.Resources["ButtonBackgroundPointerOver"] = primary ? Accent : Raised;
            button.Resources["ButtonBackgroundPressed"] = primary ? AccentPressed : Line;
            button.Resources["ButtonForegroundPointerOver"] = Foreground;
            button.Resources["ButtonForegroundPressed"] = Foreground;
            return button;
        }

        public static Border Card(Control content) => new Border
        {
            Background = Surface, CornerRadius = new CornerRadius(16), Padding = new Thickness(14),
            BorderBrush = Line, BorderThickness = new Thickness(1), Child = content
        };

        public static StackPanel Column(double spacing = 10) => new StackPanel { Spacing = spacing };

        public static ScrollViewer Page(params Control[] children)
        {
            StackPanel panel = Column(12);
            panel.Margin = new Thickness(12);
            panel.Children.AddRange(children);
            return new ScrollViewer { Content = panel };
        }

        public static Border Badge(string typeName)
        {
            (string label, string color) = typeName switch
            {
                "Texture2D" or "Texture3D" or "Texture2DArray" or "Cubemap" or "CubemapArray" => ("IMG", "#C2528B"),
                "Sprite" => ("SPR", "#B05AB8"),
                "AudioClip" => ("AUD", "#D08A32"),
                "VideoClip" => ("VID", "#C75B4A"),
                "TextAsset" => ("TXT", "#3C9D72"),
                "Mesh" => ("3D", "#3C8FB5"),
                "GameObject" => ("OBJ", "#5572C9"),
                "MonoBehaviour" or "MonoScript" => ("C#", "#7B65C7"),
                "Shader" => ("SHD", "#2F9C9C"),
                "Material" => ("MAT", "#8C8F3F"),
                "AnimationClip" or "Animator" or "AnimatorController" => ("ANI", "#A66A45"),
                "Assets" => ("AST", "#7B65C7"),
                "Recursos de imagem (.resS)" => ("RES", "#C2528B"),
                "Recursos de áudio e vídeo (.resource)" => ("RES", "#D08A32"),
                _ => ("DAT", "#5C6685")
            };

            return new Border
            {
                Width = 42, Height = 30, CornerRadius = new CornerRadius(8), Background = Brush.Parse(color),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = label, FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        // botões lado a lado, com a mesma largura
        public static Grid Row(params Control[] children)
        {
            Grid grid = new Grid { ColumnSpacing = 8 };
            for (int i = 0; i < children.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                Grid.SetColumn(children[i], i);
                grid.Children.Add(children[i]);
            }
            return grid;
        }

        public static WriteableBitmap ToBitmap(PixelImage image)
        {
            WriteableBitmap bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96),
                                                         PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using (ILockedFramebuffer buffer = bitmap.Lock())
            {
                for (int y = 0; y < image.Height; y++)
                    Marshal.Copy(image.Rgba, y * image.Width * 4, buffer.Address + y * buffer.RowBytes, image.Width * 4);
            }
            return bitmap;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:0.#} KB";
            return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        }
    }
}
