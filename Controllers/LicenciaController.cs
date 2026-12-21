using smartlunch_api.Filters;
using smartlunch_api.Models;
using smartlunch_api.Services;
using System;
using System.Net;
using System.Net.Http;
using System.Web.Http;

namespace smartlunch_api.Controllers
{
    [Authorize]
    [RoutePrefix("api/licencia")]
    public class LicenciaController : BaseApiController
    {
        [AuthorizeWith403ForForbidden(Roles = "Admin,Gerencia")]
        [HttpGet]
        [Route("estado")]
        public HttpResponseMessage Estado()
        {
            try
            {
                using (var ctx = new DataContext())
                {
                    var licencia = ServicioLicencia.Validar(ctx);
                    return JsonOk(new
                    {
                        Estado = licencia.Estado.ToString().ToUpperInvariant(),
                        Mensaje = ServicioLicencia.MensajePara(licencia),
                        licencia.UsuariosActivos,
                        licencia.UsuariosLicenciados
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
