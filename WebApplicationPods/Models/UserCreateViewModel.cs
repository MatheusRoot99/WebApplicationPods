using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace WebApplicationPods.Models
{
    public class UserCreateViewModel
    {
        public static IReadOnlyList<string> AllowedRoles { get; } =
            Array.AsReadOnly(new[] { "Admin", "Lojista", "Cliente" });

        [Required, StringLength(150)]
        public string Nome { get; set; } = string.Empty;

        [Required, StringLength(11, MinimumLength = 11)]
        [Display(Name = "CPF (apenas dígitos)")]
        public string CPF { get; set; } = string.Empty;

        [Required, StringLength(25)]
        [Display(Name = "Telefone (com DDD)")]
        public string PhoneNumber { get; set; } = string.Empty;

        [EmailAddress, StringLength(254)]
        public string? Email { get; set; }

        [Required, MinLength(12, ErrorMessage = "A senha deve ter pelo menos 12 caracteres.")]
        [DataType(DataType.Password)]
        [Display(Name = "Senha")]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Selecione um perfil.")]
        [Display(Name = "Perfil")]
        public string? Role { get; set; }
    }
}
