using System.Net.Http.Json;
using System.Text.Json;

namespace VyshBuild.Contracts;

public sealed class RemoteFailure(string service, int status, string message) : Exception(message)
{
    public string Service { get; } = service;
    public int Status { get; } = status;
}

public sealed class RemoteService(HttpClient client, string name)
{
    public async Task<T> GetAsync<T>(string path, CancellationToken ct) =>
        await SendJsonAsync<T>(HttpMethod.Get, path, null, ct);

    public async Task<T> PostAsync<T>(string path, HttpContent? body, CancellationToken ct) =>
        await SendJsonAsync<T>(HttpMethod.Post, path, body, ct);

    public async Task<byte[]> GetBytesAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, path, null, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<T> SendJsonAsync<T>(HttpMethod method, string path,
        HttpContent? body, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, ct);
        try
        {
            var result = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
            return result is null ? throw new JsonException() : result;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new RemoteFailure(name, 502, $"Сервис {name} вернул некорректный ответ.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path,
        HttpContent? body, CancellationToken ct)
    {
        HttpResponseMessage response;
        using var request = new HttpRequestMessage(method, path) { Content = body };
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new RemoteFailure(name, 503, $"Сервис {name} недоступен. Повторите запрос позже.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RemoteFailure(name, 504, $"Сервис {name} не ответил вовремя.");
        }

        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            int status = (int)response.StatusCode;
            ApiError? error = null;
            try
            {
                error = await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
            }
            if (status >= 500)
                throw new RemoteFailure(name, status is 503 or 504 ? status : 502,
                    error?.Message ?? $"Сервис {name} не смог выполнить запрос.");
            throw new RemoteFailure(name, status, error?.Message ?? $"Сервис {name} отклонил запрос.");
        }
    }
}
