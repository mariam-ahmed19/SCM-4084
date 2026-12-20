using System.Text.Json.Serialization;

namespace ServiceA;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EnrolmentStatus { Active, Cancelled }

public record Enrolment
{
    public string Id { get; init; } = "";
    public string TeamId { get; init; } = "";
    public string ResourceId { get; init; } = "";
    public int Seats { get; init; }
    public EnrolmentStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
}

public record CreateEnrolmentRequest(string? TeamId, string? ResourceId, int? Seats);

public record UpdateEnrolmentRequest(int? Seats);

public record ErrorResponse(string Error);

public class AssignmentOptions
{
    public int N { get; set; }
    public int MaxSeatsPerEnrolment { get; set; } = 5;
    public List<string> ResourceIds { get; set; } = new();
}
