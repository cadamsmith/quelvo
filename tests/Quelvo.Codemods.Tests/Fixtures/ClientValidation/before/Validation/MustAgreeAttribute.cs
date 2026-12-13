using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;

namespace Harbour.Validation
{
    public sealed class MustAgreeAttribute : RequiredAttribute, IClientValidatable
    {
        public override bool IsValid(object value) => value is true;

        IEnumerable<ModelClientValidationRule> IClientValidatable.GetClientValidationRules(ModelMetadata metadata, ControllerContext context) =>
            new[] { new ModelClientValidationRule { ValidationType = "mustagree", ErrorMessage = ErrorMessage } };
    }
}
