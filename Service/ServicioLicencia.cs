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
    public enum EstadoLicencia
    {
        Ok,
        Tope,
        Excedido,
        Invalida
    }

    public class ResultadoLicencia
    {
        public bool Ok { get; set; }
        public string Codigo { get; set; }
        public string Mensaje { get; set; }
        public int UsuariosLicenciados { get; set; }
        public int UsuariosActivos { get; set; }

        public EstadoLicencia Estado
        {
            get
            {
                if (!Ok && Codigo != ServicioLicencia.CodigoUsuariosExcedidos) return EstadoLicencia.Invalida;
                if (UsuariosActivos > UsuariosLicenciados) return EstadoLicencia.Excedido;
                if (UsuariosLicenciados > 0 && UsuariosActivos == UsuariosLicenciados) return EstadoLicencia.Tope;
                return EstadoLicencia.Ok;
            }
        }

        public string Detalle => $"Usuarios activos: {UsuariosActivos} de {UsuariosLicenciados} adquiridos.";
    }

    public static class ServicioLicencia
    {
        public const string MensajeUsuariosExcedidos =
            "Usted ha superado la cantidad de usuarios adquiridos, por favor contáctese con el proveedor de su sistema";

        public const string MensajeLicenciaInvalida =
            "La licencia del sistema no es válida para este servidor, por favor contáctese con el proveedor de su sistema";

        public const string MensajeTope =
            "La licencia llegó a su tope de usuarios. Si se da de alta o se activa un usuario más, se superará la cantidad adquirida; para ampliarla, por favor contáctese con el proveedor de su sistema";

        public const string CodigoNoEncontrada = "LICENCIA_NO_ENCONTRADA";
        public const string CodigoInvalida = "LICENCIA_INVALIDA";
        public const string CodigoMacNoCoincide = "MAC_NO_COINCIDE";
        public const string CodigoUsuariosExcedidos = "USUARIOS_EXCEDIDOS";

        private const string CarpetaLicencia = "Licencias";
        private const string ArchivoMac = "mac.txt";
        private const string ArchivoLicencia = "license.dat";
        private const int NonceSize = 12;
        private const int TagSize = 16;

        private static readonly TimeSpan DuracionCacheMacs = TimeSpan.FromMinutes(5);
        private static readonly object LockMacs = new object();
        private static HashSet<string> _macsCache;
        private static DateTime _macsCacheHastaUtc;

        public static ResultadoLicencia Validar(DataContext ctx, ILoggerService logger = null)
        {
            var dir = ObtenerDirectorioLicencia();
            if (dir == null)
            {
                logger?.LogWarning("Licencia: no se encontraron mac.txt / license.dat en %ProgramData%\\Licencias ni %APPDATA%\\Licencias");
                return Error(CodigoNoEncontrada, MensajeLicenciaInvalida);
            }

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

            var usuariosActivos = ContarUsuariosActivos(ctx);
            var excedido = usuariosActivos > usuariosLicenciados;

            if (excedido)
            {
                logger?.LogWarning("Licencia: usuarios activos superan los licenciados", new
                {
                    UsuariosActivos = usuariosActivos,
                    UsuariosLicenciados = usuariosLicenciados
                });
            }

            return new ResultadoLicencia
            {
                Ok = !excedido,
                Codigo = excedido ? CodigoUsuariosExcedidos : null,
                Mensaje = excedido ? MensajeUsuariosExcedidos : null,
                UsuariosLicenciados = usuariosLicenciados,
                UsuariosActivos = usuariosActivos
            };
        }

        public static string MensajePara(ResultadoLicencia licencia)
        {
            switch (licencia.Estado)
            {
                case EstadoLicencia.Excedido: return $"{MensajeUsuariosExcedidos}. {licencia.Detalle}";
                case EstadoLicencia.Tope: return $"{MensajeTope}. {licencia.Detalle}";
                case EstadoLicencia.Invalida: return MensajeLicenciaInvalida + ".";
                default: return "";
            }
        }

        private static int ContarUsuariosActivos(DataContext ctx)
        {
            var usuarioIntegracion = DatabaseSeeder.SmartTimeUsername;
            return (from l in ctx.sl_login
                    join u in ctx.sl_usuario on l.usuario_id equals u.id
                    where l.activo && !l.deletemark && !u.deletemark
                          && l.username != usuarioIntegracion
                    select l.id).Count();
        }

        private static ResultadoLicencia Error(string codigo, string mensaje)
        {
            return new ResultadoLicencia { Ok = false, Codigo = codigo, Mensaje = mensaje };
        }

        private static string ObtenerDirectorioLicencia()
        {
            var bases = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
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

        private static string NormalizarMac(string mac)
        {
            if (string.IsNullOrWhiteSpace(mac)) return null;
            var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            return hex.Length == 12 ? hex : null;
        }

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
            catch (NetworkInformationException)
            {
            }

            try
            {
                var scope = new ManagementScope(@"\\.\root\StandardCimv2");
                var query = new ObjectQuery("SELECT PermanentAddress, NetworkAddresses FROM MSFT_NetAdapter");
                using (var searcher = new ManagementObjectSearcher(scope, query))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        var permanente = NormalizarMac(mo["PermanentAddress"] as string);
                        if (permanente != null) macs.Add(permanente);

                        if (!(mo["NetworkAddresses"] is string[] direcciones)) continue;
                        foreach (var m in direcciones.Select(NormalizarMac).Where(m => m != null))
                            macs.Add(m);
                    }
                }
            }
            catch (ManagementException)
            {
            }
            catch (COMException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return macs;
        }

        private static byte[] SHA256Hash(byte[] data)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(data);
        }
    }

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
