using System.ComponentModel.DataAnnotations;

namespace Sanctuary.WebAPI.Models;

public class LoginRequestModel
{
    [Required(ErrorMessage = "Username is required.")]
    [StringLength(50, ErrorMessage = "Username can't be longer than 50 characters.")]
    public required string Username { get; set; }

    [Required(ErrorMessage = "Password is required.")]
    [StringLength(100, ErrorMessage = "Password can't be longer than 100 characters.")]
    public required string Password { get; set; }
}