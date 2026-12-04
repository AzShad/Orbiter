using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Orbiter.Ui;

/// <summary>
/// Logo d'Orbiter dessiné en vectoriel (même motif que l'icône) : anneau d'orbite, invite « > » et satellite.
/// Couleurs liées au thème ; la taille se règle avec Width/Height.
/// </summary>
public class OrbiterLogo : Viewbox
{
    public OrbiterLogo()
    {
        var c = new Canvas { Width = 120, Height = 120 };

        var ring = new Ellipse { Width = 80, Height = 80, StrokeThickness = 12 };
        ring.SetResourceReference(Shape.StrokeProperty, "Accent");
        Canvas.SetLeft(ring, 20); Canvas.SetTop(ring, 20);
        c.Children.Add(ring);

        var chevron = new Polyline
        {
            Points = new PointCollection { new(50, 48), new(64, 60), new(50, 72) },
            StrokeThickness = 7,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        chevron.SetResourceReference(Shape.StrokeProperty, "Text");
        c.Children.Add(chevron);

        // satellite : bordé de la couleur du fond pour « couper » l'anneau
        var sat = new Ellipse { Width = 27, Height = 27, StrokeThickness = 5, Fill = new SolidColorBrush(Color.FromRgb(0x7E, 0xE0, 0xC8)) };
        sat.SetResourceReference(Shape.StrokeProperty, "WindowBg");
        Canvas.SetLeft(sat, 84 - 13.5); Canvas.SetTop(sat, 36 - 13.5);
        c.Children.Add(sat);

        Child = c;
        Stretch = Stretch.Uniform;
    }
}
