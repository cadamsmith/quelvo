using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;
using Tidewater.Desk.Data;

namespace Tidewater.Desk.Attributes
{
    public class UniqueNameAttribute : ValidationAttribute
    {
        protected override ValidationResult IsValid(object value, ValidationContext context)
        {
            var desks = DependencyResolver.Current.GetService<IDeskRepository>();
            var all = DependencyResolver.Current.GetServices<IDeskRule>();
            return desks.Exists((string)value) ? new ValidationResult("Taken") : ValidationResult.Success;
        }
    }
}
