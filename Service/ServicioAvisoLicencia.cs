using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using System.Web.Hosting;
using smartlunch_api.Models;

namespace smartlunch_api.Services
{
    /// <summary>
    /// Aviso por mail cuando la licencia llega a su tope de usuarios.
    ///
    /// Destinatarios: usuarios activos con perfil Admin (jerarquía 1) o Gerencia (jerarquía 4), que son los que
    /// pueden crear usuarios, y que tengan email cargado. Opcionalmente, las direcciones de Licencia.AvisoMailCopia.
    ///
    /// Cuándo se manda:
    ///  - TOPE     : usuarios activos == usuarios licenciados (por ejemplo, al crear o activar el usuario 80 de 80).
    ///  - EXCEDIDO : usuarios activos  > usuarios licenciados (el caso del cartel de Warning en el login).
    /// Se revisa en el login, en el refresh del token y después de crear o activar un usuario.
    ///
    /// Para no mandar un mail en cada login, se manda como máximo uno por día y por estado. Si en el mismo día
    /// pasa de TOPE a EXCEDIDO se vuelve a avisar; de EXCEDIDO a TOPE no. El último aviso se guarda en
    /// App_Data\aviso-licencia.txt para que un reinicio del sitio no lo repita.
    ///
    /// Configuración SMTP (appSettings; la contraseña va en appSettings.secrets.config):
    ///   Smtp.Host, Smtp.Port (587), Smtp.EnableSsl (true), Smtp.User, Smtp.Password, Smtp.From
    ///   Licencia.AvisoMailCopia (opcional, varias separadas por coma o punto y coma)
    ///   Licencia.Empresa (opcional, nombre que aparece en el asunto)
    /// Si no hay Smtp.Host, no se manda nada y queda registrado en el log.
    ///
    /// Un error al enviar nunca corta el login ni el alta de usuarios: solo queda en el log.
    /// </summary>
    public static class ServicioAvisoLicencia
    {
        public const string EstadoTope = "TOPE";
        public const string EstadoExcedido = "EXCEDIDO";

        private static readonly int[] JerarquiasQueCreanUsuarios = { 1, 4 }; // Admin, Gerencia

        private static readonly object Lock = new object();
        private static bool _estadoCargado;
        private static DateTime _ultimoAvisoFecha;   // fecha (sin hora) del último aviso enviado
        private static string _ultimoAvisoEstado;    // TOPE | EXCEDIDO
        private static bool _enviando;
        private static bool _avisoSinSmtpLogueado;

        /// <summary>
        /// Después de crear o activar un usuario: vuelve a validar la licencia y avisa si llegó al tope.
        /// Nunca lanza excepción.
        /// </summary>
        public static void VerificarDespuesDeAlta(DataContext ctx, string origen, ILoggerService logger)
        {
            try
            {
                var licencia = ServicioLicencia.Validar(ctx, logger);
                VerificarYAvisar(ctx, licencia, origen, logger);
            }
            catch (Exception ex)
            {
                logger?.LogError("AvisoLicencia: error al verificar la licencia después de " + origen, ex);
            }
        }

        /// <summary>
        /// Con el resultado de ServicioLicencia.Validar: si los usuarios activos llegaron o superaron la licencia,
        /// manda el mail (como máximo uno por día y por estado). Nunca lanza excepción.
        /// </summary>
        public static void VerificarYAvisar(DataContext ctx, ResultadoLicencia licencia, string origen, ILoggerService logger)
        {
            try
            {
                if (licencia == null || licencia.UsuariosLicenciados <= 0)
                    return; // licencia inexistente / inválida / MAC: no es un tema de cantidad de usuarios

                string estado;
                if (licencia.UsuariosActivos > licencia.UsuariosLicenciados) estado = EstadoExcedido;
                else if (licencia.UsuariosActivos == licencia.UsuariosLicenciados) estado = EstadoTope;
                else return;

                var smtp = ConfiguracionSmtp.Leer();
                if (smtp == null)
                {
                    if (!_avisoSinSmtpLogueado)
                    {
                        _avisoSinSmtpLogueado = true;
                        logger?.LogWarning("AvisoLicencia: la licencia llegó a su tope pero no hay Smtp.Host configurado; no se manda mail", new
                        {
                            Estado = estado,
                            licencia.UsuariosActivos,
                            licencia.UsuariosLicenciados
                        });
                    }
                    return;
                }

                var hoy = DateTime.Today;
                lock (Lock)
                {
                    CargarEstadoGuardado(logger);
                    if (_enviando || YaAvisadoHoy(hoy, estado))
                        return;
                    _enviando = true;
                }

                List<string> destinatarios;
                try
                {
                    destinatarios = ObtenerDestinatarios(ctx);
                }
                catch
                {
                    lock (Lock) { _enviando = false; }
                    throw;
                }

                if (destinatarios.Count == 0)
                {
                    lock (Lock) { _enviando = false; }
                    logger?.LogWarning("AvisoLicencia: la licencia llegó a su tope pero ningún Admin ni Gerencia tiene email cargado", new
                    {
                        Estado = estado,
                        licencia.UsuariosActivos,
                        licencia.UsuariosLicenciados
                    });
                    return;
                }

                var mensaje = ArmarMensaje(estado, licencia, smtp.Empresa);
                var activos = licencia.UsuariosActivos;
                var licenciados = licencia.UsuariosLicenciados;

                // El envío va en segundo plano: el login o el alta no esperan al servidor de correo.
                EjecutarEnSegundoPlano(() =>
                {
                    try
                    {
                        Enviar(smtp, destinatarios, mensaje.Asunto, mensaje.Cuerpo);
                        lock (Lock)
                        {
                            _ultimoAvisoFecha = hoy;
                            _ultimoAvisoEstado = estado;
                            GuardarEstado(logger);
                        }
                        logger?.LogInformation("AvisoLicencia: mail enviado", new
                        {
                            Estado = estado,
                            Origen = origen,
                            UsuariosActivos = activos,
                            UsuariosLicenciados = licenciados,
                            Destinatarios = string.Join(", ", destinatarios)
                        });
                    }
                    catch (Exception ex)
                    {
                        logger?.LogError("AvisoLicencia: no se pudo enviar el mail", ex, new
                        {
                            Estado = estado,
                            Origen = origen,
                            Destinatarios = string.Join(", ", destinatarios)
                        });
                    }
                    finally
                    {
                        lock (Lock) { _enviando = false; }
                    }
                });
            }
            catch (Exception ex)
            {
                logger?.LogError("AvisoLicencia: error al preparar el aviso (" + origen + ")", ex);
            }
        }

        // ===================== HELPERS =====================

        private static bool YaAvisadoHoy(DateTime hoy, string estado)
        {
            if (_ultimoAvisoFecha != hoy || string.IsNullOrEmpty(_ultimoAvisoEstado))
                return false;
            // Ya se avisó EXCEDIDO hoy: cubre también TOPE. Ya se avisó TOPE: solo se repite si ahora es EXCEDIDO.
            return _ultimoAvisoEstado == EstadoExcedido || _ultimoAvisoEstado == estado;
        }

        private static List<string> ObtenerDestinatarios(DataContext ctx)
        {
            var mails =
                (from u in ctx.sl_usuario
                 join l in ctx.sl_login on u.id equals l.usuario_id
                 where !u.deletemark && l.activo && !l.deletemark
                       && u.jerarquia_id.HasValue && JerarquiasQueCreanUsuarios.Contains(u.jerarquia_id.Value)
                       && u.email != null && u.email != ""
                 select u.email).ToList();

            var copia = ConfigurationManager.AppSettings["Licencia.AvisoMailCopia"];
            if (!string.IsNullOrWhiteSpace(copia))
                mails.AddRange(copia.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries));

            return mails
                .Select(m => m.Trim())
                .Where(EsMailValido)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool EsMailValido(string mail)
        {
            if (string.IsNullOrWhiteSpace(mail)) return false;
            try
            {
                return new MailAddress(mail).Address.Equals(mail, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static (string Asunto, string Cuerpo) ArmarMensaje(string estado, ResultadoLicencia licencia, string empresa)
        {
            var sufijo = string.IsNullOrWhiteSpace(empresa) ? "" : " - " + empresa.Trim();
            var excedido = estado == EstadoExcedido;

            var asunto = excedido
                ? "SmartLunch: se superó la cantidad de usuarios de la licencia" + sufijo
                : "SmartLunch: la licencia llegó a su tope de usuarios" + sufijo;

            var sb = new StringBuilder();
            sb.AppendLine("Hola,");
            sb.AppendLine();
            if (excedido)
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

            return (asunto, sb.ToString());
        }

        private static void Enviar(ConfiguracionSmtp smtp, List<string> destinatarios, string asunto, string cuerpo)
        {
            using (var mail = new MailMessage())
            {
                mail.From = new MailAddress(smtp.From, "SmartLunch");
                foreach (var d in destinatarios)
                    mail.To.Add(d);
                mail.Subject = asunto;
                mail.Body = cuerpo;
                mail.IsBodyHtml = false;
                mail.SubjectEncoding = Encoding.UTF8;
                mail.BodyEncoding = Encoding.UTF8;

                using (var client = new SmtpClient(smtp.Host, smtp.Port))
                {
                    client.EnableSsl = smtp.EnableSsl;
                    client.DeliveryMethod = SmtpDeliveryMethod.Network;
                    client.Timeout = 30000;
                    if (!string.IsNullOrEmpty(smtp.User))
                    {
                        client.UseDefaultCredentials = false;
                        client.Credentials = new NetworkCredential(smtp.User, smtp.Password);
                    }
                    client.Send(mail);
                }
            }
        }

        private static void EjecutarEnSegundoPlano(Action accion)
        {
            if (HostingEnvironment.IsHosted)
                HostingEnvironment.QueueBackgroundWorkItem(_ => accion());
            else
                Task.Run(accion);
        }

        // ---------- Último aviso persistido (App_Data\aviso-licencia.txt, formato "yyyy-MM-dd|ESTADO") ----------

        private static string RutaEstado()
        {
            var appData = HostingEnvironment.IsHosted
                ? HostingEnvironment.MapPath("~/App_Data")
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            return Path.Combine(appData, "aviso-licencia.txt");
        }

        private static void CargarEstadoGuardado(ILoggerService logger)
        {
            if (_estadoCargado) return;
            _estadoCargado = true;
            try
            {
                var ruta = RutaEstado();
                if (!File.Exists(ruta)) return;
                var partes = File.ReadAllText(ruta).Trim().Split('|');
                if (partes.Length == 2 &&
                    DateTime.TryParseExact(partes[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha))
                {
                    _ultimoAvisoFecha = fecha.Date;
                    _ultimoAvisoEstado = partes[1];
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning("AvisoLicencia: no se pudo leer App_Data\\aviso-licencia.txt", new { Error = ex.Message });
            }
        }

        private static void GuardarEstado(ILoggerService logger)
        {
            try
            {
                var ruta = RutaEstado();
                Directory.CreateDirectory(Path.GetDirectoryName(ruta));
                File.WriteAllText(ruta, _ultimoAvisoFecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + _ultimoAvisoEstado);
            }
            catch (Exception ex)
            {
                // Sin archivo igual funciona: el control queda en memoria hasta el próximo reinicio del sitio.
                logger?.LogWarning("AvisoLicencia: no se pudo guardar App_Data\\aviso-licencia.txt", new { Error = ex.Message });
            }
        }

        private class ConfiguracionSmtp
        {
            public string Host { get; private set; }
            public int Port { get; private set; }
            public bool EnableSsl { get; private set; }
            public string User { get; private set; }
            public string Password { get; private set; }
            public string From { get; private set; }
            public string Empresa { get; private set; }

            /// <summary>Devuelve null si no hay Smtp.Host o no hay remitente.</summary>
            public static ConfiguracionSmtp Leer()
            {
                var s = ConfigurationManager.AppSettings;
                var host = (s["Smtp.Host"] ?? "").Trim();
                if (host.Length == 0) return null;

                var user = (s["Smtp.User"] ?? "").Trim();
                var from = (s["Smtp.From"] ?? "").Trim();
                if (from.Length == 0) from = user;
                if (from.Length == 0) return null;

                int port;
                if (!int.TryParse(s["Smtp.Port"], out port) || port <= 0) port = 587;

                bool ssl;
                if (!bool.TryParse(s["Smtp.EnableSsl"], out ssl)) ssl = true;

                return new ConfiguracionSmtp
                {
                    Host = host,
                    Port = port,
                    EnableSsl = ssl,
                    User = user,
                    Password = s["Smtp.Password"] ?? "",
                    From = from,
                    Empresa = s["Licencia.Empresa"]
                };
            }
        }
    }
}
