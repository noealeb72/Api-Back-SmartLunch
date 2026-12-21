using Newtonsoft.Json;
using smartlunch_api.Models.DTOs;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace smartlunch_api.Dtos
{
    public class LoginResponseDto
    {
        public string Token { get; set; }

        public UsuarioDto Usuario { get; set; }
    }

    public class AuthenticateResponse
    {
        public bool Success { get; set; }

        public string Token { get; set; }

        public UsuarioDto Usuario { get; set; }

        public string Origen { get; set; }

        public string Mensaje { get; set; }
    }

    public class LoginListadoDto
    {
        public int Id { get; set; }
        public int UsuarioId { get; set; }
        public string Username { get; set; }
        public bool Activo { get; set; }
        public bool DeleteMark { get; set; }
        public DateTime? LastLogin { get; set; }
        public string UsuarioNombreCompleto { get; set; }
    }

    public class LoginDetalleDto
    {
        public int Id { get; set; }
        public int UsuarioId { get; set; }
        public string Username { get; set; }
        public bool Estado { get; set; }
        public bool DeleteMark { get; set; }
        public DateTime? LastLogin { get; set; }
        public DateTime Createdate { get; set; }
        public string Createuser { get; set; }
        public DateTime? Updatedate { get; set; }
        public string Updateuser { get; set; }
        public string UsuarioNombreCompleto { get; set; }
        public int UsuarioLegajo { get; set; }
    }

    public class LoginCreateDto
    {
        [Required(ErrorMessage = "El ID de usuario es obligatorio")]
        [Range(1, int.MaxValue, ErrorMessage = "El ID de usuario debe ser mayor a 0")]
        public int UsuarioId { get; set; }

        [Required(ErrorMessage = "El nombre de usuario es obligatorio")]
        [StringLength(100, MinimumLength = 3, ErrorMessage = "El nombre de usuario debe tener entre 3 y 100 caracteres")]
        public string Username { get; set; }

        [Required(ErrorMessage = "La contraseña es obligatoria")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "La contraseña debe tener entre 6 y 100 caracteres")]
        public string Password { get; set; }
    }

    public class LoginUpdateDto
    {
        [Required(ErrorMessage = "El ID es obligatorio")]
        [Range(1, int.MaxValue, ErrorMessage = "El ID debe ser mayor a 0")]
        public int Id { get; set; }

        [StringLength(100, MinimumLength = 3, ErrorMessage = "El nombre de usuario debe tener entre 3 y 100 caracteres")]
        public string Username { get; set; }

        public bool Activo { get; set; }

        [StringLength(100, MinimumLength = 6, ErrorMessage = "La contraseña debe tener entre 6 y 100 caracteres")]
        public string NuevoPassword { get; set; }
    }

    public class LoginAccionDto
    {
        [Required(ErrorMessage = "El ID es obligatorio")]
        [Range(1, int.MaxValue, ErrorMessage = "El ID debe ser mayor a 0")]
        public int Id { get; set; }
    }

    public class LoginRequestDto
    {
        [Required(ErrorMessage = "El nombre de usuario es obligatorio")]
        [StringLength(100, ErrorMessage = "El nombre de usuario no puede exceder 100 caracteres.")]
        [JsonProperty("Username")]
        public string Username { get; set; }

        [Required(ErrorMessage = "La contraseña es obligatoria")]
        [StringLength(256, MinimumLength = 1, ErrorMessage = "La contraseña debe tener entre 1 y 256 caracteres.")]
        [JsonProperty("Password")]
        public string Password { get; set; }
    }

    public class LoginAuthResultDto
    {
        public bool Ok { get; set; }
        public string Mensaje { get; set; }
        public int UsuarioId { get; set; }
        public string Username { get; set; }

        public string Jerarquia { get; set; }
        public string NombreCompleto { get; set; }
        public bool Activo { get; set; }
        [JsonProperty("token")]
        public string Token { get; set; }

        [JsonProperty("refreshToken")]
        public string RefreshToken { get; set; }

        [JsonProperty(Order = 99)]
        public bool RequiereCambioClave { get; set; }

        [JsonProperty("codigoLicencia", NullValueHandling = NullValueHandling.Ignore, Order = 100)]
        public string CodigoLicencia { get; set; }

        [JsonProperty("advertenciaLicencia", NullValueHandling = NullValueHandling.Ignore, Order = 101)]
        public string AdvertenciaLicencia { get; set; }
    }

    public class RefreshTokenRequestDto
    {
        [Required(ErrorMessage = "El RefreshToken es obligatorio")]
        [JsonProperty("refreshToken")]
        public string RefreshToken { get; set; }
    }

    public class RefreshTokenResponseDto
    {
        [JsonProperty("token")]
        public string Token { get; set; }

        [JsonProperty("refreshToken")]
        public string RefreshToken { get; set; }
    }

    public class AuthenticateByLegajoRequest
    {
        [Required(ErrorMessage = "El legajo es obligatorio")]
        [StringLength(20, MinimumLength = 1, ErrorMessage = "El legajo debe tener entre 1 y 20 caracteres")]
        public string Legajo { get; set; }
    }

    public class LoginCambiarClaveDto
    {
        [Required(ErrorMessage = "El usuario_id es obligatorio")]
        public int UsuarioId { get; set; }

        public int Id { get; set; }

        [Required(ErrorMessage = "La clave actual es obligatoria")]
        public string ClaveActual { get; set; }

        [Required(ErrorMessage = "La nueva clave es obligatoria")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "La nueva contraseña debe tener entre 6 y 100 caracteres")]
        public string NuevaClave { get; set; }
    }
}
