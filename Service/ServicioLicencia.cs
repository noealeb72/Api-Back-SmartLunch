using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using smartlunch_api.App_Start;
using smartlunch_api.Models;

namespace smartlunch_api.Services
{
    /// <summary>
    /// Resultado de la validación de licencia en el login.
    /// </summary>
    public class ResultadoLicencia
    {
        public bool Ok { get; set; }

        /// <summary>LICENCIA_NO_ENCONTRADA | LICENCIA_INVALIDA | MAC_NO_COINCIDE | USUARIOS_EXCEDIDOS</summary>
        public string Codigo { get; set; }

        public string Mensaje { get; set; }
        public int UsuariosLicenciados { get; set; }
        public int UsuariosActivos { get; set; }
    }

    /// <summary>
    /// Valida la licencia generada por Instalador-Licencias.exe (punto 1):
    ///  - %ProgramData%\Licencias\mac.txt     : MAC del servidor en texto (ej. "00:09:0F:AA:00:01").
    ///  - %ProgramData%\Licencias\license.dat : AES-256-GCM, clave = SHA-256(texto de mac.txt),
    ///                                          formato = nonce(12) + ciphertext + tag(16),
    ///                                          contenido = {"users": N}.
    /// En el login se valida que la MAC guardada pertenezca a una placa de red del servidor
    /// y que los usuarios activos no superen N.
    /// </summary>
    public static class ServicioLicencia
    {
        public const string MensajeUsuariosExcedidos =
            "Usted ha superado la cantidad de usuarios adquiridos, por favor contáctese con el proveedor de su sistema";

        public const string MensajeLicenciaInvalida =
            "La licencia del sistema no es válida para este servidor, por favor contáctese con el proveedor de su sistema";

        public const string CodigoNoEncontrada = "LICENCIA_NO_ENCONTRADA";
        public const string CodigoInvalida = "LICENCIA_INVALIDA";
        public const string CodigoMacNoCoincide = "MAC_NO_COINCIDE";
        public const string CodigoUsuariosExcedidos = "USUARIOS_EXCEDIDOS";

        // Las MACs del servidor se cachean: la consulta WMI cuesta y se ejecutaría en cada login y refresh.
        private static readonly TimeSpan DuracionCacheMacs = TimeSpan.FromMinutes(5);
        private static readonly object LockMacs = new object();
        private static HashSet<string> _macsCache;
        private static DateTime _macsCacheHastaUtc;

        private const string CarpetaLicencia = "Licencias";
        private const string ArchivoMac = "mac.txt";
        private const string ArchivoLicencia = "license.dat";
        private const int NonceSize = 12;
        private const int TagSize = 16;

        /// <summary>
        /// Valida MAC + cantidad de usuarios activos. Usa el DataContext recibido para contar usuarios.
        /// </summary>
        public static ResultadoLicencia Validar(DataContext ctx, ILoggerService logger = null)
        {
            // 1) Ubicar archivos (mismo criterio que el instalador: %ProgramData%, si no %APPDATA%)
            var dir = ObtenerDirectorioLicencia();
            if (dir == null)
            {
                logger?.LogWarning("Licencia: no se encontraron mac.txt / license.dat en %ProgramData%\\Licencias ni %APPDATA%\\Licencias");
                return Error(CodigoNoEncontrada, MensajeLicenciaInvalida);
            }

            // 2) MAC guardada
            string macGuardada;
            byte[] licenciaCifrada;
            try
            {
                macGuardada = File.ReadAllText(Path.Combine(dir, ArchivoMac)).Trim();
                licenciaCifrada = File.ReadAllBytes(Path.Combine(dir, ArchivoLicencia));
            }
            catch (Exception ex)
            {
                logger?.LogError("Licencia: no se pudieron leer los archivos de licencia", ex, new { Directorio = dir });
                return Error(CodigoNoEncontrada, MensajeLicenciaInvalida);
            }

            // 3) La MAC guardada debe pertenecer a una placa de red de este servidor
            var macNormalizada = NormalizarMac(macGuardada);
            var macsServidor = ObtenerMacsServidorCacheadas();
            if (string.IsNullOrEmpty(macNormalizada) || !macsServidor.Contains(macNormalizada))
            {
                logger?.LogWarning("Licencia: la MAC licenciada no coincide con ninguna placa de red del servidor", new
                {
                    MacLicencia = macGuardada,
                    MacsServidor = string.Join(",", macsServidor)
                });
                return Error(CodigoMacNoCoincide, MensajeLicenciaInvalida);
            }

            // 4) Descifrar license.dat con SHA-256(MAC) y obtener cantidad de usuarios
            int usuariosLicenciados;
            try
            {
                var key = SHA256Hash(Encoding.UTF8.GetBytes(macGuardada));
                var json = AesGcmCng.Decrypt(key, licenciaCifrada, NonceSize, TagSize);
                var users = JObject.Parse(json)["users"];
                if (users == null)
                    throw new InvalidDataException("license.dat no contiene el campo 'users'.");
                usuariosLicenciados = users.Value<int>();
            }
            catch (Exception ex)
            {
                logger?.LogError("Licencia: license.dat inválido, adulterado o no corresponde a la MAC", ex);
                return Error(CodigoInvalida, MensajeLicenciaInvalida);
            }

            // 5) Usuarios activos (mismo criterio que el listado "solo activos": login activo y no borrado, usuario no borrado).
            //    No cuenta el login técnico de la integración SmartTime (username "smarTime"); los usuarios
            //    sincronizados desde SmartTime sí cuentan.
            var usuarioIntegracion = DatabaseSeeder.SmartTimeUsername;
            var usuariosActivos =
                (from l in ctx.sl_login
                 join u in ctx.sl_usuario on l.usuario_id equals u.id
                 where l.activo && !l.deletemark && !u.deletemark
                       && l.username != usuarioIntegracion
                 select l.id).Count();

            if (usuariosActivos > usuariosLicenciados)
            {
                logger?.LogWarning("Licencia: usuarios activos superan los licenciados", new
                {
                    UsuariosActivos = usuariosActivos,
                    UsuariosLicenciados = usuariosLicenciados
                });
                return new ResultadoLicencia
                {
                    Ok = false,
                    Codigo = CodigoUsuariosExcedidos,
                    Mensaje = MensajeUsuariosExcedidos,
                    UsuariosLicenciados = usuariosLicenciados,
                    UsuariosActivos = usuariosActivos
                };
            }

            return new ResultadoLicencia
            {
                Ok = true,
                UsuariosLicenciados = usuariosLicenciados,
                UsuariosActivos = usuariosActivos
            };
        }

        public const string EstadoOk = "OK";
        public const string EstadoTope = "TOPE";
        public const string EstadoExcedido = "EXCEDIDO";
        public const string EstadoInvalida = "INVALIDA";

        public const string MensajeTope =
            "La licencia llegó a su tope de usuarios. Si se da de alta o se activa un usuario más, se superará la cantidad adquirida; para ampliarla, por favor contáctese con el proveedor de su sistema";

        /// <summary>OK | TOPE (activos == licenciados) | EXCEDIDO (activos &gt; licenciados) | INVALIDA.</summary>
        public static string ObtenerEstado(ResultadoLicencia licencia)
        {
            if (licencia == null) return EstadoInvalida;
            if (!licencia.Ok && licencia.Codigo != CodigoUsuariosExcedidos) return EstadoInvalida;
            if (licencia.UsuariosActivos > licencia.UsuariosLicenciados) return EstadoExcedido;
            if (licencia.UsuariosLicenciados > 0 && licencia.UsuariosActivos == licencia.UsuariosLicenciados) return EstadoTope;
            return EstadoOk;
        }

        /// <summary>Texto del Warning para Admin y Gerencia según el estado (vacío si está OK).</summary>
        public static string MensajeParaEstado(string estado, ResultadoLicencia licencia)
        {
            var cantidades = licencia != null
                ? $" Usuarios activos: {licencia.UsuariosActivos} de {licencia.UsuariosLicenciados} adquiridos."
                : "";
            switch (estado)
            {
                case EstadoExcedido: return MensajeUsuariosExcedidos + "." + cantidades;
                case EstadoTope: return MensajeTope + "." + cantidades;
                case EstadoInvalida: return MensajeLicenciaInvalida + ".";
                default: return "";
            }
        }

        // ===================== HELPERS =====================

        private static ResultadoLicencia Error(string codigo, string mensaje)
        {
            return new ResultadoLicencia { Ok = false, Codigo = codigo, Mensaje = mensaje };
        }

        private static string ObtenerDirectorioLicencia()
        {
            var bases = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), // %ProgramData%
                Environment.GetEnvironmentVariable("ProgramData"),
                Environment.GetEnvironmentVariable("APPDATA")
            };

            foreach (var b in bases.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var dir = Path.Combine(b, CarpetaLicencia);
                if (File.Exists(Path.Combine(dir, ArchivoMac)) && File.Exists(Path.Combine(dir, ArchivoLicencia)))
                    return dir;
            }
            return null;
        }

        /// <summary>"00:09:0f:aa:00:01" / "00-09-0F-AA-00-01" / "00090FAA0001" → "00090FAA0001"</summary>
        private static string NormalizarMac(string mac)
        {
            if (string.IsNullOrWhiteSpace(mac)) return null;
            var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            return hex.Length == 12 ? hex : null;
        }

        /// <summary>
        /// MACs del servidor con caché de 5 minutos. Si no se obtuvo ninguna, no se cachea (se reintenta en el próximo login).
        /// Se devuelve siempre una copia para que nadie modifique el conjunto compartido.
        /// </summary>
        private static HashSet<string> ObtenerMacsServidorCacheadas()
        {
            lock (LockMacs)
            {
                if (_macsCache == null || DateTime.UtcNow >= _macsCacheHastaUtc)
                {
                    var macs = ObtenerMacsServidor();
                    _macsCache = macs.Count > 0 ? macs : null;
                    _macsCacheHastaUtc = DateTime.UtcNow.Add(DuracionCacheMacs);
                    return new HashSet<string>(macs, StringComparer.OrdinalIgnoreCase);
                }
                return new HashSet<string>(_macsCache, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// MACs de todas las placas del servidor. NetworkInterface no lista adaptadores deshabilitados,
        /// por eso se complementa con MSFT_NetAdapter (equivalente a Get-NetAdapter).
        /// </summary>
        private static HashSet<string> ObtenerMacsServidor()
        {
            var macs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    var mac = NormalizarMac(nic.GetPhysicalAddress()?.ToString());
                    if (mac != null) macs.Add(mac);
                }
            }
            catch { /* se intenta con WMI */ }

            try
            {
                var scope = new ManagementScope(@"\\.\root\StandardCimv2");
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT PermanentAddress, NetworkAddresses FROM MSFT_NetAdapter")))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        var perm = NormalizarMac(mo["PermanentAddress"] as string);
                        if (perm != null) macs.Add(perm);

                        if (mo["NetworkAddresses"] is string[] addrs)
                            foreach (var a in addrs)
                            {
                                var m = NormalizarMac(a);
                                if (m != null) macs.Add(m);
                            }
                    }
                }
            }
            catch { /* WMI no disponible: se usa solo lo obtenido por NetworkInterface */ }

            return macs;
        }

        private static byte[] SHA256Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(data);
        }
    }

    /// <summary>
    /// AES-GCM vía Windows CNG (bcrypt.dll). .NET Framework 4.8 no trae System.Security.Cryptography.AesGcm.
    /// </summary>
    internal static class AesGcmCng
    {
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out IntPtr phAlgorithm, string pszAlgId, string pszImplementation, int dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptSetProperty(IntPtr hObject, string pszProperty, byte[] pbInput, int cbInput, int dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptGenerateSymmetricKey(IntPtr hAlgorithm, out IntPtr phKey, IntPtr pbKeyObject, int cbKeyObject, byte[] pbSecret, int cbSecret, int dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDecrypt(IntPtr hKey, byte[] pbInput, int cbInput, ref AuthCipherModeInfo pPaddingInfo, byte[] pbIV, int cbIV, byte[] pbOutput, int cbOutput, out int pcbResult, int dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDestroyKey(IntPtr hKey);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr hAlgorithm, int dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct AuthCipherModeInfo
        {
            public int cbSize;
            public int dwInfoVersion;
            public IntPtr pbNonce;
            public int cbNonce;
            public IntPtr pbAuthData;
            public int cbAuthData;
            public IntPtr pbTag;
            public int cbTag;
            public IntPtr pbMacContext;
            public int cbMacContext;
            public int cbAAD;
            public long cbData;
            public int dwFlags;
        }

        /// <summary>Descifra nonce + ciphertext + tag. Lanza CryptographicException si la clave o el tag no coinciden.</summary>
        public static string Decrypt(byte[] key, byte[] data, int nonceSize, int tagSize)
        {
            if (data == null || data.Length < nonceSize + tagSize)
                throw new CryptographicException("Datos cifrados demasiado cortos.");

            var nonce = new byte[nonceSize];
            var ctLen = data.Length - nonceSize - tagSize;
            var ct = new byte[ctLen];
            var tag = new byte[tagSize];
            Buffer.BlockCopy(data, 0, nonce, 0, nonceSize);
            Buffer.BlockCopy(data, nonceSize, ct, 0, ctLen);
            Buffer.BlockCopy(data, nonceSize + ctLen, tag, 0, tagSize);

            IntPtr hAlg = IntPtr.Zero, hKey = IntPtr.Zero;
            GCHandle hNonce = default(GCHandle), hTag = default(GCHandle);
            try
            {
                Check(BCryptOpenAlgorithmProvider(out hAlg, "AES", null, 0), "BCryptOpenAlgorithmProvider");
                var mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                Check(BCryptSetProperty(hAlg, "ChainingMode", mode, mode.Length, 0), "BCryptSetProperty");
                Check(BCryptGenerateSymmetricKey(hAlg, out hKey, IntPtr.Zero, 0, key, key.Length, 0), "BCryptGenerateSymmetricKey");

                hNonce = GCHandle.Alloc(nonce, GCHandleType.Pinned);
                hTag = GCHandle.Alloc(tag, GCHandleType.Pinned);

                var info = new AuthCipherModeInfo
                {
                    cbSize = Marshal.SizeOf(typeof(AuthCipherModeInfo)),
                    dwInfoVersion = 1,
                    pbNonce = hNonce.AddrOfPinnedObject(),
                    cbNonce = nonceSize,
                    pbTag = hTag.AddrOfPinnedObject(),
                    cbTag = tagSize
                };

                var plain = new byte[ctLen];
                Check(BCryptDecrypt(hKey, ct, ctLen, ref info, null, 0, plain, plain.Length, out var written, 0), "BCryptDecrypt");
                return Encoding.UTF8.GetString(plain, 0, written);
            }
            finally
            {
                if (hNonce.IsAllocated) hNonce.Free();
                if (hTag.IsAllocated) hTag.Free();
                if (hKey != IntPtr.Zero) BCryptDestroyKey(hKey);
                if (hAlg != IntPtr.Zero) BCryptCloseAlgorithmProvider(hAlg, 0);
            }
        }

        private static void Check(int status, string fn)
        {
            if (status != 0)
                throw new CryptographicException($"{fn} falló (NTSTATUS 0x{status:X8}).");
        }
    }
}
