using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace PcGuardian.Ui;

/// <summary>
/// Ícone do app: o mesmo .ico embutido no executável (janela, barra de tarefas e bandeja).
/// </summary>
public static class AppIcons
{
    private static readonly Uri IconUri = new("pack://application:,,,/Assets/app.ico");

    /// <summary>Maior quadro do .ico — nítido no Alt+Tab e na barra de tarefas.</summary>
    public static ImageSource LoadWindowIcon()
    {
        try
        {
            using var stream = Application.GetResourceStream(IconUri)?.Stream;
            if (stream is not null)
            {
                var decoder = new IconBitmapDecoder(
                    stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

                var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
                if (frame is not null)
                {
                    frame.Freeze();
                    return frame;
                }
            }
        }
        catch
        {
            // cai no ícone genérico abaixo
        }

        return Fallback();
    }

    /// <summary>Ícone da bandeja no tamanho nativo (nítido em 100%, 125%, 150%...).</summary>
    public static Drawing.Icon LoadTrayIcon()
    {
        try
        {
            using var stream = Application.GetResourceStream(IconUri)?.Stream;
            if (stream is not null)
                return new Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch
        {
            // tenta o ícone embutido no .exe abaixo
        }

        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is not null) return icon;
            }
        }
        catch
        {
            // usa o ícone padrão do sistema
        }

        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }

    private static ImageSource Fallback()
    {
        var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
            Drawing.SystemIcons.Application.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        return source;
    }
}
