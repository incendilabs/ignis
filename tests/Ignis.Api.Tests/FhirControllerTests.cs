/*
 * Copyright (c) 2026, Incendi <info@incendi.no>
 *
 * SPDX-License-Identifier: BSD-3-Clause
 */

using System.Net;
using System.Net.Http.Headers;
using System.Text;

using FluentAssertions;

using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

using Ignis.Api.Configuration;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Spark.Engine.Service;

using Xunit;

// Avoid clash with Hl7.Fhir.Model.Task
using Task = System.Threading.Tasks.Task;

namespace Ignis.Api.Tests;

[Collection("IntegrationTests")]
public class FhirControllerTests : IClassFixture<IntegrationFixture>, IAsyncLifetime
{
    private readonly IntegrationFixture _fixture;
    private readonly HttpClient _anonymousClient;
    private readonly HttpClient _client;

    private readonly FhirJsonSerializer _serializer = new();
    private readonly FhirJsonDeserializer _deserializer = new();

    public FhirControllerTests(IntegrationFixture fixture)
    {
        _fixture = fixture;
        _anonymousClient = fixture.Factory.CreateClient();
        _client = fixture.Factory.CreateClient();
    }

    public async ValueTask InitializeAsync()
    {
        var token = await _fixture.GetClientCredentialsTokenAsync(CT);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public ValueTask DisposeAsync() => default;

    private static CancellationToken CT => TestContext.Current.CancellationToken;

    // Auth enforcement

    [Fact]
    public async Task FhirEndpoint_WithoutAuth_ReturnsUnauthorized()
    {
        var response = await _anonymousClient.GetAsync("/fhir/Patient", CT);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Metadata (AllowAnonymous)

    [Fact]
    public async Task Healthz_ReturnsOk()
    {
        var response = await _anonymousClient.GetAsync("/healthz", CT);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Metadata_ReturnsCapabilityStatement()
    {
        var response = await _anonymousClient.GetAsync("/fhir/metadata", CT);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync(CT);
        var resource = _deserializer.Deserialize<Resource>(body);
        resource.Should().BeOfType<CapabilityStatement>();
    }

    [Fact]
    public async Task Metadata_Implementation_CarriesTheDeploymentNotice()
    {
        // Spark builds its own statement, so the notice has to survive the enrichment.
        var response = await _anonymousClient.GetAsync("/fhir/metadata", CT);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var capability = _deserializer.Deserialize<CapabilityStatement>(
            await response.Content.ReadAsStringAsync(CT));

        capability.Implementation.Should().NotBeNull();
        capability.Implementation.Description.Should()
            .Be(new CapabilityStatementSettings().ImplementationDescription);
    }

    [Fact]
    public async Task Metadata_Implementation_UsesTheConfiguredDescription()
    {
        // A typo in the config section name would silently fall back to the default notice, so
        // bind through a real env var (the only source minimal hosting sees; see IntegrationFixture).
        const string configured = "Pilot deployment holding synthetic data only.";
        Environment.SetEnvironmentVariable(
            "CapabilityStatementSettings__ImplementationDescription", configured);
        try
        {
            using var factory = _fixture.Factory.WithWebHostBuilder(_ => { });
            using var client = factory.CreateClient();

            var response = await client.GetAsync("/fhir/metadata", CT);
            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var capability = _deserializer.Deserialize<CapabilityStatement>(
                await response.Content.ReadAsStringAsync(CT));

            capability.Implementation.Should().NotBeNull();
            capability.Implementation.Description.Should().Be(configured);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "CapabilityStatementSettings__ImplementationDescription", null);
        }
    }

    [Fact]
    public async Task Metadata_SupportedProfile_ListsPackageConstraintProfiles()
    {
        // The core package ships constraint profiles (e.g. vitalsigns on Observation) — enrichment
        // must advertise them under the type they constrain, while excluding base specializations
        // (the Observation StructureDefinition itself).
        var response = await _anonymousClient.GetAsync("/fhir/metadata", CT);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var capability = _deserializer.Deserialize<CapabilityStatement>(
            await response.Content.ReadAsStringAsync(CT));

        var observation = capability.Rest
            .SelectMany(rest => rest.Resource)
            .Single(r => r.Type?.ToString() == "Observation");

        observation.SupportedProfile.Should()
            .Contain("http://hl7.org/fhir/StructureDefinition/vitalsigns")
            .And.NotContain("http://hl7.org/fhir/StructureDefinition/Observation");
    }

    // Create + Read

    [Fact]
    public async Task Create_And_Read_Patient()
    {
        var patient = new Patient
        {
            Name = { new HumanName { Family = "Losen", Given = ["Skodde"] } },
            BirthDate = "1990-01-01",
        };

        // Create
        var createResponse = await PostFhirResource("Patient", patient);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var createdBody = await createResponse.Content.ReadAsStringAsync(CT);
        var created = _deserializer.Deserialize<Patient>(createdBody);
        created.Id.Should().NotBeNullOrEmpty();

        // Read
        var readResponse = await _client.GetAsync($"/fhir/Patient/{created.Id}", CT);
        readResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var readBody = await readResponse.Content.ReadAsStringAsync(CT);
        var read = _deserializer.Deserialize<Patient>(readBody);
        read.Name[0].Family.Should().Be("Losen");
    }

    // Type validation

    [Fact]
    public async Task Create_WithMismatchedType_ReturnsBadRequest()
    {
        var observation = new Observation
        {
            Status = ObservationStatus.Final,
            Code = new CodeableConcept("http://loinc.org", "72166-2"),
        };

        var response = await PostFhirResource("Patient", observation);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // Update

    [Fact]
    public async Task Update_ExistingPatient()
    {
        var patient = new Patient
        {
            Name = { new HumanName { Family = "Hansen" } },
        };

        var createResponse = await PostFhirResource("Patient", patient);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var created = _deserializer.Deserialize<Patient>(await createResponse.Content.ReadAsStringAsync(CT));
        created.Id.Should().NotBeNullOrEmpty();

        created.Name[0].Family = "Johansen";

        var updateResponse = await PutFhirResource($"Patient/{created.Id}", created);
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var readResponse = await _client.GetAsync($"/fhir/Patient/{created.Id}", CT);
        readResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var read = _deserializer.Deserialize<Patient>(await readResponse.Content.ReadAsStringAsync(CT));
        read.Name[0].Family.Should().Be("Johansen");
    }

    // Delete

    [Fact]
    public async Task Delete_ExistingPatient_ReturnsNoContent()
    {
        var patient = new Patient
        {
            Name = { new HumanName { Family = "Sansen" } },
        };

        var createResponse = await PostFhirResource("Patient", patient);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var created = _deserializer.Deserialize<Patient>(await createResponse.Content.ReadAsStringAsync(CT));
        created.Id.Should().NotBeNullOrEmpty();

        var deleteResponse = await _client.DeleteAsync($"/fhir/Patient/{created.Id}", CT);
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var readResponse = await _client.GetAsync($"/fhir/Patient/{created.Id}", CT);
        readResponse.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    // Search

    [Fact]
    public async Task Search_Patients_ReturnsBundle()
    {
        var response = await _client.GetAsync("/fhir/Patient", CT);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync(CT);
        var bundle = _deserializer.Deserialize<Bundle>(body);

        bundle.Type.Should().Be(Bundle.BundleType.Searchset);
    }

    // ConditionalDelete guard

    [Fact]
    public async Task ConditionalDelete_WithoutParams_ReturnsBadRequest()
    {
        var response = await _client.DeleteAsync("/fhir/Patient", CT);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // History

    [Fact]
    public async Task History_ReturnsBundle()
    {
        var patient = new Patient
        {
            Name = { new HumanName { Family = "Larsen" } },
        };

        var createResponse = await PostFhirResource("Patient", patient);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        var created = _deserializer.Deserialize<Patient>(await createResponse.Content.ReadAsStringAsync(CT));
        created.Id.Should().NotBeNullOrEmpty();

        var historyResponse = await _client.GetAsync($"/fhir/Patient/{created.Id}/_history", CT);
        historyResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await historyResponse.Content.ReadAsStringAsync(CT);
        var bundle = _deserializer.Deserialize<Bundle>(body);

        bundle.Type.Should().Be(Bundle.BundleType.History);
        bundle.Entry.Should().NotBeEmpty();
    }

    // Transaction validation

    [Fact]
    public async Task Transaction_WithInvalidBundleType_ReturnsBadRequest()
    {
        var bundle = new Bundle { Type = Bundle.BundleType.Collection };

        var response = await PostFhirResource(string.Empty, bundle);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // $validate (structural profile validation)

    [Fact]
    public async Task Validate_NonConformantResource_Returns200WithErrorOutcome()
    {
        // Parses fine, but declares (and violates) the vital-signs profile — so profile validation fails.
        var observation = new Observation
        {
            Status = ObservationStatus.Final,
            Code = new CodeableConcept("http://loinc.org", "85354-9"),
            Meta = new Meta { Profile = ["http://hl7.org/fhir/StructureDefinition/vitalsigns"] },
        };

        var response = await PostFhirResource("Observation/$validate", observation);

        // $validate reports findings in the outcome; it does not fail the request.
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var outcome = _deserializer.Deserialize<OperationOutcome>(await response.Content.ReadAsStringAsync(CT));
        outcome.Issue.Should().Contain(i => i.Severity == OperationOutcome.IssueSeverity.Error);
    }

    [Fact]
    public async Task Validate_ConformantResource_Returns200WithoutErrors()
    {
        var response = await PostFhirResource("Patient/$validate", new Patient { Active = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var outcome = _deserializer.Deserialize<OperationOutcome>(await response.Content.ReadAsStringAsync(CT));
        outcome.Issue.Should().NotContain(i =>
            i.Severity == OperationOutcome.IssueSeverity.Error || i.Severity == OperationOutcome.IssueSeverity.Fatal);
    }

    // Spark's strict input formatter throws on these; ErrorHandler must turn that into a 400 with an
    // OperationOutcome rather than an empty 500. Valid JSON that is not valid FHIR gets located issues.
    [Theory]
    [InlineData("""{"resourceType":"Patient","text":{"status":"generated","div":"<div xmlns=\"http://w3.org\">x</div>"}}""", true)]
    [InlineData("""{"resourceType":"Patient","text":{"status":"generated","div":"<div>x</div>"}}""", true)]
    [InlineData("""{"resourceType":"Patient","foo":1}""", true)]
    [InlineData("""{"resourceType":"Patient","gender":"nope"}""", true)]
    [InlineData("""{"resourceType":"Patient","birthDate":"12.10.2026"}""", true)]
    [InlineData("""{"name":[{"family":"X"}]}""", false)]
    [InlineData("""{"resourceType":"Patient",""", false)]
    public async Task Validate_UnparseableBody_Returns400WithErrorOutcome(string body, bool located)
    {
        var response = await PostFhirJson("Patient/$validate", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var outcome = await AssertErrorOutcome(response);
        if (located)
            outcome.Issue.Should().Contain(i => i.Expression.Any() || i.Location.Any());
    }

    [Fact]
    public async Task ValidateById_UnparseableBody_Returns400WithErrorOutcome()
    {
        var response = await PostFhirJson("Patient/x1/$validate", """{"resourceType":"Patient","gender":"nope"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await AssertErrorOutcome(response);
    }

    [Fact]
    public async Task Create_UnparseableBody_Returns400WithErrorOutcome()
    {
        var response = await PostFhirJson("Patient", """{"resourceType":"Patient","gender":"nope"}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await AssertErrorOutcome(response);
    }

    [Fact]
    public async Task Validate_WithoutAuth_ReturnsUnauthorized()
    {
        var response = await PostFhirResourceAnonymously("Patient/$validate", new Patient { Active = true });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Validate_WithoutAuth_WhenAnonymousValidationIsAllowed_ReturnsOk()
    {
        using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.PostConfigure<FeatureSettings>(o => o.AllowAnonymousValidation = true)));
        using var client = factory.CreateClient();

        var response = await PostFhirResource(client, "Patient/$validate", new Patient { Active = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Validate_WithoutFhirService_ReturnsOk()
    {
        using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IFhirService>();
                services.PostConfigure<FeatureSettings>(o => o.AllowAnonymousValidation = true);
            }));
        using var client = factory.CreateClient();

        var response = await PostFhirResource(client, "Patient/$validate", new Patient { Active = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Read_WithoutAuth_WhenAnonymousValidationIsAllowed_StaysUnauthorized()
    {
        // The flag opens $validate only — the rest of the API keeps its fallback policy.
        using var factory = _fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.PostConfigure<FeatureSettings>(o => o.AllowAnonymousValidation = true)));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/fhir/Patient", CT);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Helpers

    private Task<HttpResponseMessage> PostFhirResource(string path, Resource resource) =>
        PostFhirResource(_client, path, resource);

    private Task<HttpResponseMessage> PostFhirResourceAnonymously(string path, Resource resource) =>
        PostFhirResource(_anonymousClient, path, resource);

    private Task<HttpResponseMessage> PostFhirResource(HttpClient client, string path, Resource resource) =>
        PostFhirJson(client, path, _serializer.SerializeToString(resource));

    private Task<HttpResponseMessage> PostFhirJson(string path, string json) =>
        PostFhirJson(_client, path, json);

    private async Task<HttpResponseMessage> PostFhirJson(HttpClient client, string path, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/fhir+json");
        return await client.PostAsync($"/fhir/{path}", content, CT);
    }

    private async Task<OperationOutcome> AssertErrorOutcome(HttpResponseMessage response)
    {
        // Spark's ErrorHandler appends an issue without the required `code` (upstream bug), so a
        // strict parse of its outcome throws; what matters here is that the findings are there.
        var lenient = new FhirJsonDeserializer(new DeserializerSettings().UsingMode(DeserializationMode.Ostrich));
        var outcome = lenient.Deserialize<OperationOutcome>(await response.Content.ReadAsStringAsync(CT));
        outcome.Issue.Should().Contain(i =>
            i.Severity == OperationOutcome.IssueSeverity.Error || i.Severity == OperationOutcome.IssueSeverity.Fatal);
        return outcome;
    }

    private async Task<HttpResponseMessage> PutFhirResource(string path, Resource resource)
    {
        var json = _serializer.SerializeToString(resource);
        using var content = new StringContent(json, Encoding.UTF8, "application/fhir+json");
        return await _client.PutAsync($"/fhir/{path}", content, CT);
    }
}
