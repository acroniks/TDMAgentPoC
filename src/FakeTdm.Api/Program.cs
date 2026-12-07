using System.Text.Json.Serialization;
using FakeTdm.Api;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TdmStore>();
builder.Services.AddProblemDetails();

var app = builder.Build();

const int DefaultLimit = 10;
const int MaxLimit = 50;
const int MaxReservePerCall = 10;
const int DefaultReservationDays = 7;
const int MaxReservationDays = 30;

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var customers = app.MapGroup("/customers");

// GET /customers/search?environment=Qa&accountType=Chequing&minAccounts=2&status=Available&limit=5
customers.MapGet("/search", (
    string? environment, string? segment, string? status, string? province,
    string? name, string? accountType, int? minAccounts, int? limit,
    TdmStore store) =>
{
    var errors = new Dictionary<string, string[]>();
    var env = ParseEnum<TestEnvironment>(environment, nameof(environment), errors);
    var seg = ParseEnum<CustomerSegment>(segment, nameof(segment), errors);
    var st = ParseEnum<CustomerStatus>(status, nameof(status), errors);
    var acctType = ParseEnum<AccountType>(accountType, nameof(accountType), errors);
    if (minAccounts is < 1) errors[nameof(minAccounts)] = ["Must be 1 or greater."];
    if (limit is < 1 or > MaxLimit) errors[nameof(limit)] = [$"Must be between 1 and {MaxLimit}."];
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    var query = new CustomerQuery(env, seg, st, province, name, acctType, minAccounts, limit ?? DefaultLimit);
    return Results.Ok(store.Search(query));
});

customers.MapGet("/{id}", (string id, TdmStore store) =>
    store.GetCustomer(id) is { } c ? Results.Ok(c) : Results.NotFound());

customers.MapPost("/", (CreateCustomerRequest req, TdmStore store) =>
{
    var errors = Validate(req);
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    var created = store.CreateCustomer(req);
    return Results.Created($"/customers/{created.Id}", created);
});

var reservations = app.MapGroup("/reservations");

// POST /reservations  { "customerIds": ["CUST-0001"], "reservedBy": "jdoe", "purpose": "...", "durationDays": 7 }
reservations.MapPost("/", (CreateReservationRequest req, TdmStore store) =>
{
    var ids = (req.CustomerIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
        .Select(id => id.Trim().ToUpperInvariant()).Distinct().ToList();

    var errors = new Dictionary<string, string[]>();
    if (ids.Count == 0) errors["customerIds"] = ["At least one customer ID is required."];
    else if (ids.Count > MaxReservePerCall) errors["customerIds"] = [$"At most {MaxReservePerCall} per call."];
    if (string.IsNullOrWhiteSpace(req.ReservedBy)) errors["reservedBy"] = ["Required: the user the records are reserved for."];
    if (req.DurationDays is < 1 or > MaxReservationDays) errors["durationDays"] = [$"Must be between 1 and {MaxReservationDays}."];
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    var outcome = store.Reserve(ids, req.ReservedBy!, req.Purpose,
        TimeSpan.FromDays(req.DurationDays ?? DefaultReservationDays));

    if (outcome.NotFound is { } missing)
        return Results.Problem(statusCode: 404, title: "Unknown customer IDs. Nothing was reserved.",
            extensions: new Dictionary<string, object?> { ["customerIds"] = missing });
    if (outcome.Conflicts is { } held)
        return Results.Problem(statusCode: 409, title: "Some customers are already reserved. Nothing was reserved.",
            extensions: new Dictionary<string, object?>
            {
                ["conflicts"] = held.Select(r => new { ReservationId = r.Id, r.CustomerId, r.ReservedBy, r.ExpiresAt })
            });
    return Results.Created("/reservations", outcome.Created);
});

// GET /reservations?reservedBy=jdoe&customerId=CUST-0001&activeOnly=false
reservations.MapGet("/", (string? reservedBy, string? customerId, bool? activeOnly, TdmStore store) =>
    Results.Ok(store.ListReservations(new ReservationQuery(reservedBy, customerId, activeOnly ?? true))));

reservations.MapGet("/{id}", (string id, TdmStore store) =>
    store.GetReservation(id) is { } r ? Results.Ok(r) : Results.NotFound());

// Releasing keeps the row (sets releasedAt) so the table stays a usage history.
reservations.MapDelete("/{id}", (string id, TdmStore store) =>
    store.Release(id) is { } r ? Results.Ok(r) : Results.NotFound());

app.Run();

static T? ParseEnum<T>(string? value, string field, Dictionary<string, string[]> errors) where T : struct, Enum
{
    if (string.IsNullOrWhiteSpace(value)) return null;
    if (Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) return parsed;
    errors[field] = [$"'{value}' is not valid. Allowed: {string.Join(", ", Enum.GetNames<T>())}."];
    return null;
}

static Dictionary<string, string[]> Validate(CreateCustomerRequest req)
{
    var errors = new Dictionary<string, string[]>();
    if (string.IsNullOrWhiteSpace(req.FirstName)) errors["firstName"] = ["Required."];
    if (string.IsNullOrWhiteSpace(req.LastName)) errors["lastName"] = ["Required."];
    if (req.DateOfBirth is null) errors["dateOfBirth"] = ["Required (yyyy-MM-dd)."];
    else if (req.DateOfBirth > DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-18)))
        errors["dateOfBirth"] = ["Customer must be at least 18."];
    if (string.IsNullOrWhiteSpace(req.Province) || req.Province.Trim().Length != 2)
        errors["province"] = ["Required two-letter province code, e.g. ON."];
    if (req.Environment is null)
        errors["environment"] = [$"Required. Allowed: {string.Join(", ", Enum.GetNames<TestEnvironment>())}."];
    if (req.Accounts is { Count: > 10 }) errors["accounts"] = ["At most 10 accounts per customer."];
    return errors;
}
