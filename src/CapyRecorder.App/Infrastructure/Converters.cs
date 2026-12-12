using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CapyRecorder.App.Infrastructure
{
    /// <summary>简单字符串 → 几何图标（24×24 viewbox，描边用）。集中一处便于统一图标风格。</summary>
    public sealed class GeometryIconConverter : IValueConverter
    {
        private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
        {
            ["record"] = "M3.5 5.5 H20.5 A1.5 1.5 0 0 1 22 7 V16 A1.5 1.5 0 0 1 20.5 17.5 H3.5 A1.5 1.5 0 0 1 2 16 V7 A1.5 1.5 0 0 1 3.5 5.5 Z M8 19.5 H16 M10 9.2 L15.2 11.7 L10 14.2 Z",
            ["library"] = "M4 4.5 H9.5 V10.5 H4 Z M14.5 4.5 H20 V10.5 H14.5 Z M4 13.5 H9.5 V19.5 H4 Z M14.5 13.5 H20 V19.5 H14.5 Z",
            ["support"] = "M5.5 4 H18.5 A2 2 0 0 1 20.5 6 V13 A2 2 0 0 1 18.5 15 H12 L7.5 19 V15 H5.5 A2 2 0 0 1 3.5 13 V6 A2 2 0 0 1 5.5 4 Z M8 8.5 H16 M8 11.4 H13",
            ["activate"] = "M12 3.2 L19 6 V12 C19 16.2 16 18.6 12 20.4 C8 18.6 5 16.2 5 12 V6 Z M8.8 11.6 L11.2 14 L15.4 9.6",
            ["settings"] = "M4 7 H20 M4 12 H20 M4 17 H20 M8.5 4.6 V9.4 M15.5 9.6 V14.4 M10.5 14.6 V19.4",
            ["play"] = "M8.5 5.2 L19 12 L8.5 18.8 Z",
            ["pause"] = "M8.5 5.5 H11.5 V18.5 H8.5 Z M13.5 5.5 H16.5 V18.5 H13.5 Z",
            ["stop"] = "M6.5 6.5 H17.5 V17.5 H6.5 Z",
            ["folder"] = "M3.2 7.2 A2 2 0 0 1 5.2 5.2 H9.5 L11.8 7.6 H18.8 A2 2 0 0 1 20.8 9.6 V17.8 A2 2 0 0 1 18.8 19.8 H5.2 A2 2 0 0 1 3.2 17.8 Z",
            ["trash"] = "M4 7 H20 M9.2 7 V4.8 H14.8 V7 M6.2 7 L7.3 19.6 H16.7 L17.8 7 M10.2 10.2 V16.4 M13.8 10.2 V16.4",
            ["copy"] = "M8.6 8.4 H17 A2 2 0 0 1 19 10.4 V19 A2 2 0 0 1 17 21 H8.6 A2 2 0 0 1 6.6 19 V10.4 A2 2 0 0 1 8.6 8.4 Z M6.6 8.4 V5.4 A2 2 0 0 1 8.6 3.4 H15.4",
            ["close"] = "M6 6 L18 18 M18 6 L6 18",
            ["minimize"] = "M6 12 H18",
            ["maximize"] = "M5.5 5.5 H18.5 V18.5 H5.5 Z",
            ["chevron"] = "M7 10 L12 15 L17 10",
            ["chevron-right"] = "M10 7 L15 12 L10 17",
            ["check"] = "M5 12.8 L9.4 17.2 L19 6.4",
            ["search"] = "M10.8 4.5 A6.3 6.3 0 1 0 10.8 17.1 A6.3 6.3 0 0 0 10.8 4.5 Z M15.6 15.6 L20.5 20.5",
            ["qr"] = "M4 4 H9.6 V9.6 H4 Z M14.4 4 H20 V9.6 H14.4 Z M4 14.4 H9.6 V20 H4 Z M14.4 14.4 H16.8 V16.8 H14.4 Z M17.6 17.6 H20 V20 H17.6 Z M14.4 18.8 H16.4 V20 H14.4 Z",
            ["mic"] = "M12 3.6 A2.9 2.9 0 0 1 14.9 6.5 V11.5 A2.9 2.9 0 0 1 9.1 11.5 V6.5 A2.9 2.9 0 0 1 12 3.6 Z M6.6 11.6 A5.4 5.4 0 0 0 17.4 11.6 M12 17 V20.4 M8.8 20.4 H15.2",
            ["mute"] = "M12 3.6 A2.9 2.9 0 0 1 14.9 6.5 V11.5 A2.9 2.9 0 0 1 12 14.4 M6.6 11.6 A5.4 5.4 0 0 0 17.4 11.6 M12 17 V20.4 M8.8 20.4 H15.2 M4.4 4.4 L19.6 19.6",
            ["volume"] = "M4.5 9.4 H7.6 L11.6 5.6 V18.4 L7.6 14.6 H4.5 Z M14.8 9.2 A4 4 0 0 1 14.8 14.8 M17 6.8 A7.2 7.2 0 0 1 17 17.2",
            ["disk"] = "M4 6.5 H20 V17.5 H4 Z M4 10.5 H20 M6.6 14 H9",
            ["warn"] = "M12 3.6 L21 19.6 H3 Z M12 9 V13.4 M12 16 V17",
            ["clock"] = "M12 4 A8 8 0 1 0 12 20 A8 8 0 0 0 12 4 Z M12 7.4 V12.4 L15.4 14.4",
            ["monitor"] = "M3.5 5.5 H20.5 V16 H3.5 Z M8 19.5 H16 M12 16 V19.5",
            ["camera"] = "M3.5 8.5 H15.5 V17.5 H3.5 Z M15.5 11.2 L20.5 8.6 V17.4 L15.5 14.8 Z",
            ["external"] = "M13.5 4.5 H19.5 V10.5 M19.5 4.5 L11.5 12.5 M17 14.2 V18.8 A1.7 1.7 0 0 1 15.3 20.5 H5.2 A1.7 1.7 0 0 1 3.5 18.8 V8.7 A1.7 1.7 0 0 1 5.2 7 H9.8",
            ["info"] = "M12 3.8 A8.2 8.2 0 1 0 12 20.2 A8.2 8.2 0 0 0 12 3.8 Z M12 10.6 V16.4 M12 7.6 V8.5",
            ["shield"] = "M12 3.2 L19 6 V12 C19 16.2 16 18.6 12 20.4 C8 18.6 5 16.2 5 12 V6 Z",
            ["arrow-down"] = "M12 4.5 V19.5 M6 13.5 L12 19.5 L18 13.5",
            ["spark"] = "M12 3.5 L13.9 9.6 L20 11.5 L13.9 13.4 L12 19.5 L10.1 13.4 L4 11.5 L10.1 9.6 Z"
        };

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var key = value as string;
            if (string.IsNullOrWhiteSpace(key)) key = parameter as string;
            if (key != null && Map.TryGetValue(key, out var data))
                return Geometry.Parse(data);
            return Geometry.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public bool Invert { get; set; }
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool b = value is bool v && v;
            if (Invert) b = !b;
            return b ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is Visibility vis && vis == Visibility.Visible;
    }

    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => !(value is bool b && b);
    }

    /// <summary>字符串为空 → Collapsed（用于错误提示行占位但不出高度）。</summary>
    public sealed class EmptyToCollapsedConverter : IValueConverter
    {
        public bool Invert { get; set; }
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var empty = string.IsNullOrWhiteSpace(value as string);
            if (Invert) empty = !empty;
            return empty ? Visibility.Collapsed : Visibility.Visible;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public sealed class EqualsToBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return parameter;
            return Binding.DoNothing;
        }
    }

    public sealed class BytesTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double bytes = value is long l ? l : value is double d ? d : 0;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
            return i == 0 ? $"{bytes:0} {units[0]}" : $"{bytes:0.##} {units[i]}";
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>TimeSpan → mm:ss / h:mm:ss。</summary>
    public sealed class DurationTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not TimeSpan t) return "00:00";
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public sealed class PercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double d = value is double v ? v : 0;
            return $"{d:0}%";
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
