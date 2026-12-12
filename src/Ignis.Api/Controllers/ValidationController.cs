/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

using System.Net;

using Hl7.Fhir.Model;

using Ignis.Api.Authorization;
using Ignis.Validation;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;

using Spark.Engine.Core;

namespace Ignis.Api.Controllers;

/// <summary>The <c>$validate</c> operation. Has no dependency on the FHIR store, so it can run without one.</summary>
[Route("fhir"), ApiController, EnableCors]
[Authorize(Policy = ValidationPolicies.Validate)]
public class ValidationController(IProfileValidationService profileValidation) : ControllerBase
{
    /// <summary>
    /// Validate a resource against a profile (<c>?profile=</c> canonical), its declared
    /// <c>meta.profile</c>, or — by default — its base type.
    /// </summary>
    [HttpPost("{type}/{id}/$validate"), Tags("Validation")]
    public ActionResult<FhirResponse> Validate(string type, string id, Resource resource) => ValidateResource(type, resource);

    /// <summary>Validate a resource against a profile, its <c>meta.profile</c>, or its base type.</summary>
    [HttpPost("{type}/$validate"), Tags("Validation")]
    public ActionResult<FhirResponse> Validate(string type, Resource resource) => ValidateResource(type, resource);

    private ActionResult<FhirResponse> ValidateResource(string type, Resource resource)
    {
        // A body that does not parse never reaches here: Spark's strict input formatter rejects it
        // with a 400 and a located OperationOutcome (via ErrorHandler in Program.cs).
        if (resource.TypeName != type)
            return new ActionResult<FhirResponse>(
                Respond.WithError(HttpStatusCode.BadRequest, "Resource type does not match endpoint."));

        // $validate's 'profile' parameter is 0..1; reject repeats rather than join them into a bad canonical.
        var profiles = Request.Query["profile"];
        if (profiles.Count > 1)
            return new ActionResult<FhirResponse>(
                Respond.WithError(HttpStatusCode.BadRequest, "Only one 'profile' parameter is supported."));

        var outcome = profileValidation.Validate(resource, profiles.Count == 1 ? profiles[0] : null);
        return new ActionResult<FhirResponse>(new FhirResponse(HttpStatusCode.OK, outcome));
    }
}
