using System.Windows;
using System.Windows.Media;

namespace Skim;

public sealed class Plane : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(ActualWidth / 200, ActualHeight / 160));
        Fold("M8,69 Q4,66 11,64 L188,9 Q195,7 191,14 L69,91 Z", "#8AB5FF", "#336CFF", 124);
        Fold("M69,91 L190,10 92,110 78,146 Q76,151 74,145 Z", "#0C3CBC", "#173786", 95);
        Fold("M75,147 L92,102 126,115 Z", "#1E51D2", "#0E3195", 45);
        Fold("M91,104 L190,10 141,141 Q139,146 134,142 Z", "#478DFF", "#1748E4", 66);
        Fold("M8,66 L191,9 70,91 Z", "#B5D4FF", "#508DFF", 70);
        Fold("M69,91 L190,10 71,93 Z", "#EFFAFF", "#87BCFF", 50);
        Fold("M92,104 L190,10 95,106 Z", "#CEE6FF", "#659BFF", 30);
        Fold("M75,146 L91,104 93,105 Z", "#427DF2", "#78ABFF", 90);
        dc.Pop();

        void Fold(string path, string start, string end, double angle)
        {
            var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start),
                (Color)ColorConverter.ConvertFromString(end), angle);
            dc.DrawGeometry(brush, null, Geometry.Parse(path));
        }
    }
}
