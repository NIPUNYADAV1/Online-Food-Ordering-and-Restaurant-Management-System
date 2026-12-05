using System.ComponentModel.DataAnnotations;

namespace FoodDelivery.Api.DTOs;

public sealed record ChatRequest(
    [property: Required, StringLength(1000, MinimumLength = 1)] string Message,
    [property: Required] IReadOnlyList<ChatMessage> History);

public sealed record ChatMessage(
    [property: Required] string Role,
    [property: Required, StringLength(1000, MinimumLength = 1)] string Content);
