using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Api.Attributes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Jellyfin.Server.Filters
{
    /// <summary>
    /// Mark parameter as deprecated if it has the <see cref="ParameterObsoleteAttribute"/>.
    /// </summary>
    public class ParameterObsoleteFilter : IOperationFilter
    {
        /// <inheritdoc />
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            foreach (var parameterDescription in context.ApiDescription.ParameterDescriptions)
            {
                if (!parameterDescription
                    .CustomAttributes()
                    .OfType<ParameterObsoleteAttribute>()
                    .Any())
                {
                    continue;
                }

                if (operation.Parameters is null)
                {
                    continue;
                }

                MarkParameterDeprecated(operation.Parameters, parameterDescription.Name);
            }
        }

        private static void MarkParameterDeprecated(IList<IOpenApiParameter> parameters, string name)
        {
            foreach (var parameter in parameters)
            {
                if (parameter is OpenApiParameter concreteParam
                    && string.Equals(concreteParam.Name, name, StringComparison.Ordinal))
                {
                    concreteParam.Deprecated = true;
                    break;
                }
            }
        }
    }
}
