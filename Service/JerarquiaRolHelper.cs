using System.Linq;

namespace smartlunch_api.Services
{
    public static class JerarquiaRolHelper
    {
        public const int JerarquiaAdmin = 1;
        public const int JerarquiaCocina = 2;
        public const int JerarquiaComensal = 3;
        public const int JerarquiaGerencia = 4;

        public static readonly int[] JerarquiasQueGestionanUsuarios = { JerarquiaAdmin, JerarquiaGerencia };

        public static string RolDesdeJerarquia(int? jerarquia_id)
        {
            if (!jerarquia_id.HasValue) return "User";
            switch (jerarquia_id.Value)
            {
                case JerarquiaAdmin: return "Admin";
                case JerarquiaCocina: return "Cocina";
                case JerarquiaComensal: return "Comensal";
                case JerarquiaGerencia: return "Gerencia";
                default: return "User";
            }
        }

        public static bool GestionaUsuarios(int? jerarquia_id)
        {
            return jerarquia_id.HasValue && JerarquiasQueGestionanUsuarios.Contains(jerarquia_id.Value);
        }
    }
}
