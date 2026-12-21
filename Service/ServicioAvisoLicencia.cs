using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Hosting;
using smartlunch_api.Models;

namespace smartlunch_api.Services
{
    public static class ServicioAvisoLicencia
    {
        private const string ArchivoUltimoAviso = "aviso-licencia.txt";
        private const string FormatoFecha = "yyyy-MM-dd";

        private static readonly object Lock = new object();
        private static UltimoAviso _ultimoAviso;
        private static bool _enviando;
        private static bool _sinSmtpRegistrado;

        public static Func<IServicioCorreo> CrearServicioCorreo { get; set; } = () => new ServicioCorreo();

        public static void VerificarDespuesDeAlta(DataContext ctx, string origen, ILoggerService logger)
        {
            try
            {
                VerificarYAvisar(ctx, ServicioLicencia.Validar(ctx, logger), origen, logger);
            }
            catch (Exception ex)
            {
                logger?.LogError("AvisoLicencia: error al verificar la licencia después de " + origen, ex);
            }
        }

        public static void VerificarYAvisar(DataContext ctx, ResultadoLicencia licencia, string origen, ILoggerService logger)
        {
            var reservado = false;
            try
            {
                if (licencia == null) return;

                var estado = licencia.Estado;
                if (estado != EstadoLicencia.Tope && estado != EstadoLicencia.Excedido) return;

                var correo = CrearServicioCorreo();
                if (!correo.Configurado)
                {
                    RegistrarSinSmtp(estado, licencia, logger);
                    return;
                }

                var hoy = DateTime.Today;
                reservado = ReservarEnvio(hoy, estado, logger);
                if (!reservado) return;

                var destinatarios = ObtenerDestinatarios(ctx);
                if (destinatarios.Count == 0)
                {
                    LiberarEnvio();
                    reservado = false;
                    logger?.LogWarning("AvisoLicencia: ningún Admin ni Gerencia tiene email cargado", new
                    {
                        Estado = estado.ToString(),
                        licencia.UsuariosActivos,
                        licencia.UsuariosLicenciados
                    });
                    return;
                }

                var asunto = ArmarAsunto(estado);
                var cuerpo = ArmarCuerpo(estado, licencia);
                EnSegundoPlano(() => Enviar(correo, destinatarios, asunto, cuerpo, hoy, estado, origen, logger));
                reservado = false;
            }
            catch (Exception ex)
            {
                if (reservado) LiberarEnvio();
                logger?.LogError("AvisoLicencia: error al preparar el aviso (" + origen + ")", ex);
            }
        }

        private static void Enviar(IServicioCorreo correo, List<string> destinatarios, string asunto, string cuerpo,
            DateTime fecha, EstadoLicencia estado, string origen, ILoggerService logger)
        {
            try
            {
                correo.Enviar(destinatarios, asunto, cuerpo);
                lock (Lock)
                {
                    _ultimoAviso = new UltimoAviso(fecha, estado);
                    GuardarUltimoAviso(logger);
                }
                logger?.LogInformation("AvisoLicencia: mail enviado", new
                {
                    Estado = estado.ToString(),
                    Origen = origen,
                    Destinatarios = string.Join(", ", destinatarios)
                });
            }
            catch (Exception ex)
            {
                logger?.LogError("AvisoLicencia: no se pudo enviar el mail", ex, new
                {
                    Estado = estado.ToString(),
                    Origen = origen
                });
            }
            finally
            {
                LiberarEnvio();
            }
        }

        private static bool ReservarEnvio(DateTime hoy, EstadoLicencia estado, ILoggerService logger)
        {
            lock (Lock)
            {
                if (_ultimoAviso == null) _ultimoAviso = LeerUltimoAviso(logger);
                if (_enviando || _ultimoAviso.Cubre(hoy, estado)) return false;
                _enviando = true;
                return true;
            }
        }

        private static void LiberarEnvio()
        {
            lock (Lock) { _enviando = false; }
        }

        private static void RegistrarSinSmtp(EstadoLicencia estado, ResultadoLicencia licencia, ILoggerService logger)
        {
            if (_sinSmtpRegistrado) return;
            _sinSmtpRegistrado = true;
            logger?.LogWarning("AvisoLicencia: la licencia llegó a su tope pero no hay SMTP configurado", new
            {
                Estado = estado.ToString(),
                licencia.UsuariosActivos,
                licencia.UsuariosLicenciados
            });
        }

        private static List<string> ObtenerDestinatarios(DataContext ctx)
        {
            var jerarquias = JerarquiaRolHelper.JerarquiasQueGestionanUsuarios;
            var mails =
                (from u in ctx.sl_usuario
                 join l in ctx.sl_login on u.id equals l.usuario_id
                 where !u.deletemark && l.activo && !l.deletemark
                       && u.jerarquia_id.HasValue && jerarquias.Contains(u.jerarquia_id.Value)
                       && u.email != null && u.email != ""
                 select u.email).ToList();

            var copia = ConfigurationManager.AppSettings["Licencia.AvisoMailCopia"];
            if (!string.IsNullOrWhiteSpace(copia))
                mails.AddRange(copia.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries));

            return mails
                .Select(m => m.Trim())
                .Where(ServicioCorreo.EsDireccionValida)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string ArmarAsunto(EstadoLicencia estado)
        {
            var empresa = ConfigurationManager.AppSettings["Licencia.Empresa"];
            var sufijo = string.IsNullOrWhiteSpace(empresa) ? "" : " - " + empresa.Trim();
            return estado == EstadoLicencia.Excedido
                ? "SmartLunch: se superó la cantidad de usuarios de la licencia" + sufijo
                : "SmartLunch: la licencia llegó a su tope de usuarios" + sufijo;
        }

        private static string ArmarCuerpo(EstadoLicencia estado, ResultadoLicencia licencia)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Hola,");
            sb.AppendLine();

            if (estado == EstadoLicencia.Excedido)
            {
                sb.AppendLine(ServicioLicencia.MensajeUsuariosExcedidos + ".");
                sb.AppendLine();
                sb.AppendLine("Mientras se supere la cantidad adquirida, todos los usuarios verán este aviso al ingresar al sistema. " +
                              "Para regularizarlo, dé de baja a los usuarios excedentes o amplíe la licencia.");
            }
            else
            {
                sb.AppendLine("La licencia de SmartLunch llegó a su tope de usuarios.");
                sb.AppendLine();
                sb.AppendLine("Si se da de alta o se activa un usuario más, se superará la cantidad adquirida. " +
                              "Para ampliar la licencia, por favor contáctese con el proveedor de su sistema.");
            }

            sb.AppendLine();
            sb.AppendLine("Usuarios adquiridos: " + licencia.UsuariosLicenciados);
            sb.AppendLine("Usuarios activos: " + licencia.UsuariosActivos);
            sb.AppendLine("Fecha: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("Este es un mensaje automático de SmartLunch. Se envía a los usuarios con perfil Administrador y Gerencia.");
            return sb.ToString();
        }

        private static void EnSegundoPlano(Action accion)
        {
            if (HostingEnvironment.IsHosted)
                HostingEnvironment.QueueBackgroundWorkItem(_ => accion());
            else
                Task.Run(accion);
        }

        private static string RutaUltimoAviso()
        {
            var appData = HostingEnvironment.IsHosted
                ? HostingEnvironment.MapPath("~/App_Data")
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            return Path.Combine(appData, ArchivoUltimoAviso);
        }

        private static UltimoAviso LeerUltimoAviso(ILoggerService logger)
        {
            try
            {
                var ruta = RutaUltimoAviso();
                if (!File.Exists(ruta)) return UltimoAviso.Ninguno;

                var partes = File.ReadAllText(ruta).Trim().Split('|');
                if (partes.Length == 2
                    && DateTime.TryParseExact(partes[0], FormatoFecha, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha)
                    && Enum.TryParse(partes[1], true, out EstadoLicencia estado))
                {
                    return new UltimoAviso(fecha.Date, estado);
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning("AvisoLicencia: no se pudo leer " + ArchivoUltimoAviso, new { Error = ex.Message });
            }
            return UltimoAviso.Ninguno;
        }

        private static void GuardarUltimoAviso(ILoggerService logger)
        {
            try
            {
                var ruta = RutaUltimoAviso();
                Directory.CreateDirectory(Path.GetDirectoryName(ruta));
                File.WriteAllText(ruta, _ultimoAviso.Fecha.ToString(FormatoFecha, CultureInfo.InvariantCulture) + "|" + _ultimoAviso.Estado);
            }
            catch (Exception ex)
            {
                logger?.LogWarning("AvisoLicencia: no se pudo guardar " + ArchivoUltimoAviso, new { Error = ex.Message });
            }
        }

        private sealed class UltimoAviso
        {
            public static readonly UltimoAviso Ninguno = new UltimoAviso(DateTime.MinValue, EstadoLicencia.Ok);

            public UltimoAviso(DateTime fecha, EstadoLicencia estado)
            {
                Fecha = fecha;
                Estado = estado;
            }

            public DateTime Fecha { get; }
            public EstadoLicencia Estado { get; }

            public bool Cubre(DateTime fecha, EstadoLicencia estado)
            {
                if (Fecha != fecha) return false;
                return Estado == EstadoLicencia.Excedido || Estado == estado;
            }
        }
    }
}
