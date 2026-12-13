using System.Collections.Generic;
using System.Web.Mvc;
using Microsoft.AspNetCore.Mvc.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.Localization;

namespace Harbour.Validation
{
    public class TideWindowAttributeAdapter : AttributeAdapterBase<TideWindowAttribute>
    {
        public TideWindowAttributeAdapter(TideWindowAttribute attribute, IStringLocalizer stringLocalizer)
            : base(attribute, stringLocalizer)
        {
        }

        public override void AddValidation(ClientModelValidationContext context)
        {
            // Checked on the server only: the tide table isn't sent to the browser.
        }

        /// <summary>The attribute's message with the display name, as MVC 5's ErrorMessage (ADR 0208).</summary>
        public override string GetErrorMessage(ModelValidationContextBase validationContext) =>
            GetErrorMessage(validationContext.ModelMetadata, validationContext.ModelMetadata.GetDisplayName());
    }
}
