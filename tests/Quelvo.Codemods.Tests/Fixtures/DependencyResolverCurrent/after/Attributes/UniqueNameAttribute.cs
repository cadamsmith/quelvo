using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;
using Tidewater.Desk.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Tidewater.Desk.Attributes
{
    public class UniqueNameAttribute : ValidationAttribute
    {
        protected override ValidationResult IsValid(object value, ValidationContext context)
        {
            var desks = CurrentServices.Value.GetService<IDeskRepository>();
            var all = CurrentServices.Value.GetServices<IDeskRule>();
            return desks.Exists((string)value) ? new ValidationResult("Taken") : ValidationResult.Success;
        }
    }
}
