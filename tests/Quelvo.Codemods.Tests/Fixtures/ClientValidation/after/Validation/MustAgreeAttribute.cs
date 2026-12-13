using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Harbour.Validation
{
    public sealed class MustAgreeAttribute : RequiredAttribute, IClientModelValidator
    {
        public override bool IsValid(object value) => value is true;

        void IClientModelValidator.AddValidation(ClientModelValidationContext context)
        {
            context.Attributes.TryAdd("data-val", "true");
            context.Attributes.TryAdd("data-val-mustagree", ErrorMessage ?? "");
        }
    }
}
