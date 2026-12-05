using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FoodDelivery.Api.Data;
using FoodDelivery.Api.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace FoodDelivery.Api.Controllers;

[ApiController]
[Route("api/chat")]
public sealed class ChatController(
    FoodDbContext db,
    IConfiguration configuration,
    IHttpClientFactory httpClientFactory,
    ILogger<ChatController> logger) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(16_384)]
    [EnableRateLimiting("chat")]
    public async Task<ActionResult<ChatReply>> Reply(ChatRequest request, CancellationToken cancellationToken)
    {
        var apiKey = configuration["OPENROUTER_API_KEY"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Chat assistance is not configured. Set the OPENROUTER_API_KEY environment variable." });

        if (string.IsNullOrWhiteSpace(request.Message))
            return BadRequest(new { message = "Enter a message for the assistant." });

        if (request.History.Count > 12)
            return BadRequest(new { message = "Chat history can contain at most 12 messages." });

        if (request.History.Any(message => message is null
                || (message.Role != "user" && message.Role != "assistant")
                || string.IsNullOrWhiteSpace(message.Content)))
            return BadRequest(new { message = "Chat history can only contain non-empty user and assistant messages." });

        var menu = await (
            from item in db.FoodItems.AsNoTracking()
            join restaurant in db.Restaurants.AsNoTracking()
                on item.RestaurantId equals restaurant.Id
            where item.IsAvailable && restaurant.IsActive
            orderby restaurant.Name, item.Name
            select new
            {
                restaurantName = restaurant.Name,
                restaurant.Cuisine,
                foodName = item.Name,
                item.Description,
                item.Category,
                item.Price
            })
            .Take(100)
            .ToListAsync(cancellationToken);

        var systemMessage = $"""
            You are Goodfood's friendly food-ordering assistant. Help customers discover food, compare menu items,
            and use this ordering website. Be concise, warm, and practical. Recommend only items present in the menu
            below; if the menu does not answer a question, say so and suggest contacting the restaurant. Prices are INR.
            Do not claim to place, change, or track orders, and do not guarantee allergen or dietary safety; advise
            customers to confirm ingredients with the restaurant.

            Available menu:
            {JsonSerializer.Serialize(menu)}
            """;

        var messages = new List<object> { new { role = "system", content = systemMessage } };
        messages.AddRange(request.History.Select(message => (object)new
        {
            role = message.Role,
            content = message.Content
        }));
        messages.Add(new { role = "user", content = request.Message.Trim() });

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = configuration["OpenRouter:Model"] ?? "openai/gpt-4o-mini",
                messages,
                max_tokens = 400,
                temperature = 0.6
            })
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Headers.Add("X-Title", "Goodfood");

        using var response = await httpClientFactory.CreateClient("OpenRouter")
            .SendAsync(httpRequest, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("OpenRouter returned HTTP {StatusCode} for a chat request.", (int)response.StatusCode);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "The assistant is temporarily unavailable. Please try again shortly." });
        }

        string? reply;
        try
        {
            using var responseJson = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = responseJson.RootElement;
            reply = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0
                && choices[0].ValueKind == JsonValueKind.Object
                && choices[0].TryGetProperty("message", out var responseMessage)
                && responseMessage.ValueKind == JsonValueKind.Object
                && responseMessage.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.String
                    ? content.GetString()
                    : null;
        }
        catch (JsonException)
        {
            logger.LogWarning("OpenRouter returned an invalid chat response.");
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "The assistant returned an invalid response. Please try again." });
        }
        if (string.IsNullOrWhiteSpace(reply))
        {
            logger.LogWarning("OpenRouter returned an empty chat response.");
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "The assistant returned an empty response. Please try again." });
        }

        return Ok(new ChatReply(reply.Trim()));
    }
}

public sealed record ChatReply(string Reply);
