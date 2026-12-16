using System.Globalization;
using System.Windows;
using System.Windows.Data;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>Arrow for the transfer's direction, or a folder.</summary>
public sealed class TransferGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        TransferItem { IsDirectory: true } => "",
        TransferItem { Direction: TransferDirection.Upload } => "",
        TransferItem => "",
        _ => "",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"1.2 MB of 3.0 MB" while copying, the size when done. Values: transferred, total, state, isDirectory.</summary>
public sealed class TransferBytesConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [long done, long total, TransferState state, bool isDir] || isDir) return "";
        return state switch
        {
            TransferState.Running => $"{Format.Size(done)} of {Format.Size(total)}",
            TransferState.Failed or TransferState.Cancelled when done > 0 => $"{Format.Size(done)} of {Format.Size(total)}",
            _ => Format.Size(total),
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SpeedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double d ? Format.Speed(d) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Words for a transfer's state. Values: state, error, isDirectory.</summary>
public sealed class TransferStatusConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [TransferState state, var error, bool isDir]) return "";
        return state switch
        {
            TransferState.Queued => "Waiting",
            TransferState.Running => isDir ? "Reading folder…" : "Copying",
            TransferState.Done => isDir ? "Folder ready" : "Done",
            TransferState.Skipped => "Skipped: already there",
            TransferState.Cancelled => "Cancelled",
            TransferState.Failed => error as string ?? "Failed",
            _ => state.ToString(),
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the bound bool is false.</summary>
public sealed class CollapsedWhenTrueConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
