using System.IO;
using System.Runtime.InteropServices;

namespace NeuroDocs.Services;

/// <summary>Manda una carpeta a la Papelera de reciclaje de Windows (se puede recuperar desde ahí).</summary>
public static class Papelera
{
    /// <summary>Null si la carpeta quedó en la Papelera (o no existía); si no, el motivo.</summary>
    public static string? EnviarCarpeta(string carpeta)
    {
        if (!Directory.Exists(carpeta)) return null;
        if (EsCarpetaProtegida(carpeta))
            return $"«{carpeta}» es una carpeta del sistema o del usuario: no se manda a la Papelera.";
        var operacion = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(carpeta).TrimEnd(Path.DirectorySeparatorChar) + "\0\0", // lista terminada en doble nulo
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };
        int codigo = SHFileOperation(ref operacion);
        if (codigo != 0 || operacion.fAnyOperationsAborted)
            return $"Windows no pudo mandar la carpeta a la Papelera (código {codigo}). ¿Hay un archivo abierto en Word o en otro programa?";
        return Directory.Exists(carpeta) ? "La carpeta sigue ahí: puede que algún archivo esté abierto en otro programa." : null;
    }

    /// <summary>Raíz de un disco, el perfil del usuario o sus carpetas conocidas (Escritorio, Documentos…).</summary>
    internal static bool EsCarpetaProtegida(string carpeta)
    {
        string ruta = Path.GetFullPath(carpeta).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetPathRoot(ruta)?.TrimEnd(Path.DirectorySeparatorChar) is { } raiz &&
            string.Equals(ruta, raiz, StringComparison.OrdinalIgnoreCase))
            return true;
        Environment.SpecialFolder[] conocidas =
        [
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
        ];
        return conocidas.Select(Environment.GetFolderPath).Where(p => p.Length > 0)
                        .Any(p => string.Equals(ruta, p.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) ||
               string.Equals(Path.GetFileName(ruta), "Downloads", StringComparison.OrdinalIgnoreCase);
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT operacion);
}
