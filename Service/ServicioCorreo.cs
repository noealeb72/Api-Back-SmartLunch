using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;

namespace smartlunch_api.Services
{
    public interface IServicioCorreo
    {
        bool Configurado { get; }
        void Enviar(IEnumerable<string> destinatarios, string asunto, string cuerpo);
    }

    public class ServicioCorreo : IServicioCorreo
    {
        private const int PuertoPorDefecto = 587;
        private const int TimeoutMs = 30000;

        private readonly string _host;
        private readonly int _puerto;
        private readonly bool _ssl;
        private readonly string _usuario;
        private readonly string _password;
        private readonly string _remitente;
        private readonly string _nombreRemitente;

        public ServicioCorreo()
        {
            var config = ConfigurationManager.AppSettings;
            _host = (config["Smtp.Host"] ?? "").Trim();
            _usuario = (config["Smtp.User"] ?? "").Trim();
            _password = config["Smtp.Password"] ?? "";
            _remitente = (config["Smtp.From"] ?? "").Trim();
            if (_remitente.Length == 0) _remitente = _usuario;
            _nombreRemitente = (config["Smtp.FromName"] ?? "SmartLunch").Trim();

            if (!int.TryParse(config["Smtp.Port"], out _puerto) || _puerto <= 0) _puerto = PuertoPorDefecto;
            if (!bool.TryParse(config["Smtp.EnableSsl"], out _ssl)) _ssl = true;
        }

        public bool Configurado => _host.Length > 0 && _remitente.Length > 0;

        public void Enviar(IEnumerable<string> destinatarios, string asunto, string cuerpo)
        {
            if (!Configurado)
                throw new InvalidOperationException("SMTP sin configurar (Smtp.Host / Smtp.From).");

            var lista = (destinatarios ?? Enumerable.Empty<string>()).Where(EsDireccionValida).ToList();
            if (lista.Count == 0)
                throw new ArgumentException("No hay destinatarios válidos.", nameof(destinatarios));

            using (var mensaje = new MailMessage())
            using (var cliente = CrearCliente())
            {
                mensaje.From = new MailAddress(_remitente, _nombreRemitente);
                lista.ForEach(d => mensaje.To.Add(d));
                mensaje.Subject = asunto;
                mensaje.Body = cuerpo;
                mensaje.SubjectEncoding = Encoding.UTF8;
                mensaje.BodyEncoding = Encoding.UTF8;
                cliente.Send(mensaje);
            }
        }

        public static bool EsDireccionValida(string direccion)
        {
            if (string.IsNullOrWhiteSpace(direccion)) return false;
            try
            {
                return new MailAddress(direccion).Address.Equals(direccion.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private SmtpClient CrearCliente()
        {
            var cliente = new SmtpClient(_host, _puerto)
            {
                EnableSsl = _ssl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = TimeoutMs
            };

            if (_usuario.Length > 0)
            {
                cliente.UseDefaultCredentials = false;
                cliente.Credentials = new NetworkCredential(_usuario, _password);
            }

            return cliente;
        }
    }
}
