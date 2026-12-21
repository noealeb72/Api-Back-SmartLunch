using smartlunch_api.Filters;
using smartlunch_api.Models;
using smartlunch_api.Services;
using System;
using System.Net;
using System.Net.Http;
using System.Web.Http;

namespace smartlunch_api.Controllers
{
    /// <summary>
    /// Estado de la licencia de usuarios, para el aviso fijo que ven Admin y Gerencia en el front.
    /// </summary>
    [Authorize]
    [RoutePrefix("api/licencia")]
    public class LicenciaController : BaseApiController
    {
        /// <summary>
        /// GET api/licencia/estado
        /// Estado: OK | TOPE (activos == licenciados) | EXCEDIDO (activos &gt; licenciados) | INVALIDA (sin licencia, MAC, archivo).
        /// Mensaje: texto para mostrar (vacío si Estado = OK).
        /// </summary>
        [AuthorizeWith403ForForbidden(Roles = "Admin,Gerencia")]
        [HttpGet]
        [Route("estado")]
        public HttpResponseMessage Estado()
        {
            try
            {
                using (var ctx = new DataContext())
                {
                    // Sin logger: el front consulta esto seguido y los problemas ya quedan en el log del login.
                    var licencia = ServicioLicencia.Validar(ctx);
                    var estado = ServicioLicencia.ObtenerEstado(licencia);

                    return JsonOk(new
                    {
                        Estado = estado,
                        Mensaje = ServicioLicencia.MensajeParaEstado(estado, licencia),
                        UsuariosActivos = licencia.UsuariosActivos,
                        UsuariosLicenciados = licencia.UsuariosLicenciados
                    });
                }
            }
            catch (Exception)
            {
                return JsonError("Error al obtener el estado de la licencia.", HttpStatusCode.InternalServerError);
            }
        }
    }
}
