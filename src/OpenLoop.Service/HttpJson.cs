using System.Text;
using System.Text.Json;
using Puppet.Core.Serialization;

namespace OpenLoop.Service
{
    /// <summary>
    /// System.Net.Http.Json 的 AOT 安全替身（同名扩展，调用点不用改）：
    /// 写方向走 Puppet 的手写写出器——AOT 下 STJ 造不出匿名类型的反射转换器；
    /// 读方向仍是 STJ 反射反序列化——具名类在 AOT 下可用（位置 record 不行）。
    /// 用法：文件里去掉 <c>using System.Net.Http.Json;</c>，本命名空间的同名方法自动接管。
    /// </summary>
    internal static class HttpJsonExtensions
    {
        public static Task<T> GetFromJsonAsync<T>(this HttpClient client, string path,
            JsonSerializerOptions options, CancellationToken ct)
            => SendAsync<T>(client, new HttpRequestMessage(HttpMethod.Get, path), options, ct);

        public static Task<HttpResponseMessage> PostAsJsonAsync<T>(this HttpClient client, string path, T body,
            JsonSerializerOptions options, CancellationToken ct)
            => client.PostAsync(path, JsonContent.Create(body, options), ct);

        public static async Task<T> ReadFromJsonAsync<T>(this HttpContent content, JsonSerializerOptions options,
            CancellationToken ct)
            => Json.Deserialize<T>(await content.ReadAsStringAsync(ct).ConfigureAwait(false), options);

        private static async Task<T> SendAsync<T>(HttpClient client, HttpRequestMessage request,
            JsonSerializerOptions options, CancellationToken ct)
        {
            using (request)
            using (var response = await client.SendAsync(request, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(options, ct).ConfigureAwait(false);
            }
        }
    }

    internal static class JsonContent
    {
        private static readonly JsonSerializerOptions Default = new(JsonSerializerDefaults.Web);

        public static StringContent Create(object value, JsonSerializerOptions options = null)
            => new(Json.Serialize(value, options ?? Default), Encoding.UTF8, "application/json");
    }
}
