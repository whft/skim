using System.Windows;
using System.Windows.Media;

namespace Skim;

public sealed class Plane : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(ActualWidth / 200, ActualHeight / 160));
        Fold("M68,89 L191,9 142,139 114,123 78,146 Q75,149 74,144 Z", "#133FB2", "#112E86", 95);
        Fold("M76,146 L93,102 126,115 Z", "#275ADC", "#0E3195", 45);
        Fold("M91,104 L190,10 141,141 Q139,146 134,142 Z", "#478DFF", "#1748E4", 66);
        Fold("M8,69 Q3,66 11,64 L187,9 Q191,8 191,10 L69,92 Z", "#A2CCFF", "#407BFF", 66);
        Fold("M69,90 L191,9 69,93 Z", "#EFFAFF", "#87BCFF", 50);
        Fold("M91,104 L190,10 94,106 Z", "#CEE6FF", "#659BFF", 30);
        Fold("M76,146 L91,104 93,105 Z", "#427DF2", "#78ABFF", 90);
        dc.Pop();

        void Fold(string path, string start, string end, double angle)
        {
            var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start),
                (Color)ColorConverter.ConvertFromString(end), angle);
            dc.DrawGeometry(brush, null, Geometry.Parse(path));
        }
    }
}
