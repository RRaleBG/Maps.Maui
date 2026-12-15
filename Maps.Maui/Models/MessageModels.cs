using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record MessageContact(
    [property: JsonPropertyName("userId")] Guid UserId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("lastText")] string? LastText,
    [property: JsonPropertyName("lastAt")] DateTimeOffset? LastAt,
    [property: JsonPropertyName("lastFromMe")] bool LastFromMe,
    [property: JsonPropertyName("unread")] int Unread,
    [property: JsonPropertyName("photoUrl")] string? PhotoUrl = null);

public sealed record DirectAttachment(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("contentType")] string ContentType,
    [property: JsonPropertyName("sizeBytes")] long SizeBytes,
    [property: JsonPropertyName("isImage")] bool IsImage,
    [property: JsonPropertyName("url")] string Url);

public sealed record DirectMessage(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("senderUserId")] Guid SenderUserId,
    [property: JsonPropertyName("recipientUserId")] Guid RecipientUserId,
    [property: JsonPropertyName("senderName")] string? SenderName,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("readAt")] DateTimeOffset? ReadAt,
    [property: JsonPropertyName("attachment")] DirectAttachment? Attachment = null);

public sealed record DirectMessagesRead(
    [property: JsonPropertyName("readerUserId")] Guid ReaderUserId,
    [property: JsonPropertyName("readAt")] DateTimeOffset ReadAt);
