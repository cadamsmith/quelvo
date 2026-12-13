using System;
using System.Runtime.InteropServices;

namespace WindowsApis.Web.Printing;

// Synthetic fixture: an invented COM label printer, late bound and through an imported interface.
[ComImport, Guid("00000000-0000-0000-0000-000000000002"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ILabelPrinter
{
    void Print(string text);
}

public static class LabelPrinter
{
    public static void Print(string text)
    {
        var type = Type.GetTypeFromProgID("Contoso.LabelPrinter");
        var printer = (ILabelPrinter)Activator.CreateInstance(type!)!;
        try
        {
            printer.Print(text);
        }
        finally
        {
            Marshal.ReleaseComObject(printer);
        }
    }
}
