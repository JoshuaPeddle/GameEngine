using System;
using System.Globalization;
using System.IO;
using Avalonia.Data.Converters;

namespace GameEngine.Editor.Converters
{
    public sealed class FileNameConverter : IValueConverter
    {
        public static readonly FileNameConverter Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Path.GetFileName(value as string);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
