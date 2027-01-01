using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Windows.Forms;
using Renci.SshNet;

namespace ProjetInfo
{
    public partial class Form_choix_versions
    {
        private static async Task<T> ReadModrinthJsonAsync<T>(string uri)
        {
            using (HttpResponseMessage response = await ModrinthClient.GetAsync(uri))
            {
                response.EnsureSuccessStatusCode();
                using (Stream stream = await response.Content.ReadAsStreamAsync())
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private static async Task<T> ReadModrinthJsonAsync<T>(string uri, CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await ModrinthClient.GetAsync(uri, HttpCompletionOption.ResponseContentRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                using (Stream stream = await response.Content.ReadAsStreamAsync())
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        private static async Task<CurseForgeResponse<T>> ReadCurseForgeJsonAsync<T>(string uri, string apiKey)
        {
            try
            {
                // La clé reste propre à cette requête et n'est pas ajoutée aux en-têtes du client partagé.
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Headers.Add("x-api-key", apiKey);
                    using (HttpResponseMessage response = await ModrinthClient.SendAsync(request))
                    {
                        await EnsureCurseForgeSuccessAsync(response);
                        using (Stream stream = await response.Content.ReadAsStreamAsync())
                            return (CurseForgeResponse<T>)new DataContractJsonSerializer(typeof(CurseForgeResponse<T>)).ReadObject(stream);
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                throw new HttpRequestException("CurseForge GET " + new Uri(uri).AbsolutePath + ProjetInfo.AppLanguage.Text(" failed: ", " a échoué : ") + ex.Message, ex);
            }
        }

        private static async Task<CurseForgeResponse<T>> ReadCurseForgeJsonAsync<T>(string uri, string apiKey, CancellationToken cancellationToken)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Headers.Add("x-api-key", apiKey);
                    using (HttpResponseMessage response = await ModrinthClient.SendAsync(request, cancellationToken))
                    {
                        await EnsureCurseForgeSuccessAsync(response);
                        using (Stream stream = await response.Content.ReadAsStreamAsync())
                            return (CurseForgeResponse<T>)new DataContractJsonSerializer(typeof(CurseForgeResponse<T>)).ReadObject(stream);
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                throw new HttpRequestException("CurseForge GET " + new Uri(uri).AbsolutePath + ProjetInfo.AppLanguage.Text(" failed: ", " a échoué : ") + ex.Message, ex);
            }
        }

        private static async Task EnsureCurseForgeSuccessAsync(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode)
                return;

            string details = await response.Content.ReadAsStringAsync();
            if (details.Length > 1000)
                details = details.Substring(0, 1000);
            string message = ProjetInfo.AppLanguage.Text("CurseForge returned HTTP ", "CurseForge a renvoyé HTTP ") + (int)response.StatusCode + " (" + response.ReasonPhrase + ").";
            if (!string.IsNullOrWhiteSpace(details))
                message += ProjetInfo.AppLanguage.Text(" Details: ", " Détails : ") + details;
            throw new HttpRequestException(message);
        }

    }
}
