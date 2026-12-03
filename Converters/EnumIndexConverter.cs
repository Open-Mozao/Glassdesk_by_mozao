using System;
using System.Globalization;
using System.Windows.Data;

namespace GlassDesk.Converters;

/// <summary>
/// 枚举 ↔ ComboBox.SelectedIndex 双向转换。
/// 约定：枚举定义顺序必须与 ComboBoxItem 顺序一致（面板里已按顺序排好）。
/// </summary>
public sealed class EnumIndexConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null) return -1;

        var value0 = System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
        return value0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not int index || index < 0)
            return Binding.DoNothing;

        var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (!enumType.IsEnum)
            return Binding.DoNothing;

        var values = Enum.GetValues(enumType);
        if (index >= values.Length)
            return Binding.DoNothing;

        return values.GetValue(index)!;
    }
}
