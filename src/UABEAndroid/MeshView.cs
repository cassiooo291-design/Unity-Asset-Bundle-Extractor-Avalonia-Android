using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace UABEAndroid
{
    // Pré-visualização 3D: arrastar para rodar, botões para aproximar.
    public class MeshView : UserControl
    {
        private const int RenderSize = 480;

        private readonly MeshModel model;
        private readonly Image image = new Image { Stretch = Stretch.Uniform };
        private WriteableBitmap? bitmap;
        private float yaw = 0.5f, pitch = 0.25f, zoom = 1;
        private bool rendering, pending;
        private Point? last;

        public MeshView(MeshModel model, params Control[] actions)
        {
            this.model = model;

            Border area = new Border { Background = Ui.Surface, Child = image };
            area.PointerPressed += (_, e) =>
            {
                last = e.GetPosition(area);
                e.Pointer.Capture(area);
                e.Handled = true;
            };
            area.PointerMoved += (_, e) =>
            {
                if (last == null)
                    return;
                Point point = e.GetPosition(area);
                yaw += (float)(point.X - last.Value.X) * 0.012f;
                pitch = Math.Clamp(pitch + (float)(point.Y - last.Value.Y) * 0.012f, -1.55f, 1.55f);
                last = point;
                Draw();
            };
            area.PointerReleased += (_, e) =>
            {
                last = null;
                e.Pointer.Capture(null);
            };
            area.PointerCaptureLost += (_, _) => last = null;

            Button farther = Ui.Button("−");
            Button reset = Ui.Button("Repor");
            Button closer = Ui.Button("+");
            farther.Click += (_, _) => { zoom = Math.Max(0.2f, zoom / 1.3f); Draw(); };
            closer.Click += (_, _) => { zoom = Math.Min(12, zoom * 1.3f); Draw(); };
            reset.Click += (_, _) => { yaw = 0.5f; pitch = 0.25f; zoom = 1; Draw(); };

            StackPanel bottom = Ui.Column(8);
            bottom.Margin = new Thickness(12);
            bottom.Children.Add(Ui.Row(farther, reset, closer));
            bottom.Children.Add(Ui.Text(
                $"{model.VertexCount} vértices · {model.TriangleCount} triângulos · arrasta para rodar", 12, false, Ui.Muted));
            bottom.Children.AddRange(actions);

            DockPanel panel = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(bottom);
            panel.Children.Add(area);
            Content = panel;

            Draw();
        }

        // desenha em segundo plano; pedidos feitos entretanto são juntados num só
        private async void Draw()
        {
            if (rendering)
            {
                pending = true;
                return;
            }

            rendering = true;
            try
            {
                do
                {
                    pending = false;
                    float y = yaw, p = pitch, z = zoom;
                    PixelImage frame = await Task.Run(() => MeshRenderer.Render(model, RenderSize, y, p, z));
                    WriteableBitmap? old = bitmap;
                    bitmap = Ui.ToBitmap(frame);
                    image.Source = bitmap;
                    old?.Dispose();
                } while (pending);
            }
            catch (Exception ex)
            {
                Content = Ui.Text("Não foi possível desenhar o modelo: " + ex.Message);
            }
            finally
            {
                rendering = false;
            }
        }
    }
}
