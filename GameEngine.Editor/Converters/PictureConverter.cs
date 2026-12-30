using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace GameEngine.Editor.Converters
{
    // A picture that comes with the editor, from its address.
    public sealed class PictureConverter : IValueConverter
    {
        public static readonly PictureConverter Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is Uri address && AssetLoader.Exists(address) ? new Bitmap(AssetLoader.Open(address)) : null;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
