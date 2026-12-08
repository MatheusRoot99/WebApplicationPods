using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.ComponentModel.DataAnnotations;

namespace WebApplicationPods.Models
{
    public class LoginViewModel
    {
        [Required(ErrorMessage = "Informe Telefone, CPF ou e-mail")]
        [Display(Name = "Telefone, CPF ou e-mail")]
        [StringLength(254)]
        public string TelefoneOuCpf { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe a senha")]
        [DataType(DataType.Password)]
        [Display(Name = "Senha")]
        [StringLength(1024)]
        public string Senha { get; set; } = string.Empty;

        [Display(Name = "Lembrar-me")]
        public bool LembrarMe { get; set; }

        [ValidateNever]
        public string? ReturnUrl { get; set; }
    }
}
