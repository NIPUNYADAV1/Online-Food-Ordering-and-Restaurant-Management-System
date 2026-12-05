using System.ComponentModel.DataAnnotations;

namespace FoodDelivery.Api.DTOs;

public sealed record ChatRequest(
    [param: Required, StringLength(1000, MinimumLength = 1)] string Message,
    [param: Required] IReadOnlyList<ChatMessage> History);

public sealed record ChatMessage(
    [param: Required] string Role,
    [param: Required, StringLength(1000, MinimumLength = 1)] string Content);
