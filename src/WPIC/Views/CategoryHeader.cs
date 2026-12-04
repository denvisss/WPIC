using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WPIC.Views;

/// <summary>
/// Заголовок группы каталога и твиков: иконка категории, название и счётчик.
/// Раньше эта разметка собиралась в двух местах почти одинаково.
/// </summary>
internal static class CategoryHeader
{
    /// <summary>Иконка + название + бейдж со счётчиком. trailing — необязательный элемент справа.</summary>
    public static FrameworkElement Create(
        string geometry, string gradientResource, string title, string count, FrameworkElement? trailing = null)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new Path
        {
            Width = 18, Height = 18, Stretch = Stretch.Uniform,
            Data = Geometry.Parse(geometry),
            StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Stroke = (Brush)Application.Current.FindResource(gradientResource),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14,
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(CreateBadge(count));

        if (trailing == null) return stack;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(stack, 0);
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(stack);
        grid.Children.Add(trailing);
        return grid;
    }

    private static Border CreateBadge(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 11 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        return new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = block
        };
    }
}
