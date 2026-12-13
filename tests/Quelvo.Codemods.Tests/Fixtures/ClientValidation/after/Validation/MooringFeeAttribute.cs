using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Web.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.Globalization;

namespace Harbour.Validation
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class MooringFeeAttribute : ValidationAttribute, IClientModelValidator
    {
        public MooringFeeAttribute(int ceiling)
        {
            Ceiling = ceiling;
        }

        public int Ceiling { get; }

        public string Currency { get; set; } = "EUR";

        public override bool IsValid(object value) => value is decimal fee && fee <= Ceiling;

        public void AddValidation(ClientModelValidationContext context)
        {
            context.Attributes.TryAdd("data-val", "true");
            context.Attributes.TryAdd("data-val-mooringfee", FormatErrorMessage(context.ModelMetadata.GetDisplayName()) ?? "");
            context.Attributes.TryAdd("data-val-mooringfee-ceiling", Convert.ToString(Ceiling, CultureInfo.InvariantCulture));
            context.Attributes.TryAdd("data-val-mooringfee-currency", Currency.ToString());
        }
    }
}
