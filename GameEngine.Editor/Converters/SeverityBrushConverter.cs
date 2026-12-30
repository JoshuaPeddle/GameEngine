using Avalonia.Data.Converters;
using Avalonia.Media;
using System;
using System.Globalization;

namespace GameEngine.Editor.Converters
{
    public class SeverityBrushConverter : IValueConverter
    {
        public static readonly SeverityBrushConverter Instance = new();

        private static readonly IBrush Error = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x7A));
        private static readonly IBrush Warning = new SolidColorBrush(Color.FromRgb(0xE3, 0xAC, 0x5C));

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is true ? Error : Warning;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
