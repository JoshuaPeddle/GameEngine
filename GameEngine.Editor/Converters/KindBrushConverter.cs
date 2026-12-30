using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace GameEngine.Editor.Converters
{
    // The small coloured words in the list of steps. Where the logic graph has a word for the
    // same thing, its colour is used here too.
    public sealed class KindBrushConverter : IValueConverter
    {
        public static readonly KindBrushConverter Instance = new();

        private static readonly IBrush Level = Brush.Parse("#6FB1FF");
        private static readonly IBrush Code = Brush.Parse("#FFD166");
        private static readonly IBrush Art = Brush.Parse("#FF9BD2");
        private static readonly IBrush Sound = Brush.Parse("#5FD0CF");
        private static readonly IBrush Play = Brush.Parse("#6FD28C");
        private static readonly IBrush Build = Brush.Parse("#C9B458");
        private static readonly IBrush You = Brush.Parse("#B493F5");
        private static readonly IBrush Other = Brush.Parse("#9AA5B8");

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            "LEVEL" => Level,
            "CODE" => Code,
            "ART" => Art,
            "SOUND" => Sound,
            "PLAY" => Play,
            "BUILD" or "TEST" or "RELEASE" => Build,
            "YOU" => You,
            _ => Other
        };

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
