using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace OpenSkydive;

// Standalone perspective viewport fixture. Only keyboard events control it.
internal sealed class CameraSurface : Window
{
    readonly PerspectiveCamera camera = new(new(0, 0, 0), new(0, 0, -1), new(0, 1, 0), 68);
    readonly Stopwatch elapsed = new();
    int direction;
    double yaw;
    readonly bool reverse;
    public CameraSurface(bool reverse = false)
    {
        this.reverse = reverse;
        Title = "视角练习    ·    按住 ← / → 旋转视角";
        Width = 760; Height = 480; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(33, 39, 46));
        var world = new Model3DGroup();
        world.Children.Add(new AmbientLight(Colors.White));
        void Cube(double x, double y, double z, double size, Color color)
        {
            var mesh = new MeshGeometry3D();
            for (int i = 0; i < 8; i++)
                mesh.Positions.Add(new(x + ((i & 1) - .5) * size, y + (((i >> 1) & 1) - .5) * size, z + (((i >> 2) & 1) - .5) * size));
            mesh.TriangleIndices = new Int32Collection(new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7 });
            world.Children.Add(new GeometryModel3D(mesh, new DiffuseMaterial(new SolidColorBrush(color))));
        }
        for (int j = 0; j < 6; j++) for (int i = -5; i < 9; i++)
                Cube(i * 2, -2, -4 - j * 2, 1.92, (i + j) % 2 == 0 ? Colors.DimGray : Colors.SlateGray);
        Cube(-2, 0, -6, 1, Colors.LightGray);
        Cube(1, -.5, -9, 1.2, Colors.Gray);
        Cube(3, 0, -8, 1, Colors.Orange);
        var screen = new Viewport3D { Camera = camera };
        screen.Children.Add(new ModelVisual3D { Content = world });
        Content = screen;
        ContentRendered += (_, _) => Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (!e.IsRepeat && e.Key is Key.Left or Key.Right)
            {
                Update(); direction = e.Key == Key.Right ? 1 : -1;
            }
        };
        PreviewKeyUp += (_, e) => { Update(); direction = 0; };
        Deactivated += (_, _) => direction = 0;
        CompositionTarget.Rendering += Render;
        Closed += (_, _) => CompositionTarget.Rendering -= Render;
    }
    void Render(object? sender, EventArgs args) => Update();
    void Update()
    {
        yaw += direction * elapsed.Elapsed.TotalSeconds * (reverse ? -.67 : .84);
        elapsed.Restart();
        camera.LookDirection = new(Math.Sin(yaw), 0, -Math.Cos(yaw));
    }
}
