using ChocolateyAppMaker.Services.Interfaces;
using System.Text;
using System.Text.Json;

namespace ChocolateyAppMaker.Services.Implementations
{
    public class TranslationService : ITranslationService
    {
        private readonly HttpClient _httpClient;

        public TranslationService(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<string> TranslateToRussianAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return text;

            try
            {
                if (text.Any(c => c >= 0x0400 && c <= 0x04FF)) return text;

                var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=ru&dt=t&ie=UTF-8&oe=UTF-8&q={System.Net.WebUtility.UrlEncode(text)}";
                var response = await _httpClient.GetAsync(url);

                if (!response.IsSuccessStatusCode) return text;

                var bytes = await response.Content.ReadAsByteArrayAsync();
                var jsonString = Encoding.UTF8.GetString(bytes);

                using (JsonDocument doc = JsonDocument.Parse(jsonString))
                {
                    var root = doc.RootElement;
                    if (root.GetArrayLength() > 0)
                    {
                        var sentences = root[0];
                        var result = "";
                        foreach (var sentence in sentences.EnumerateArray())
                        {
                            if (sentence.GetArrayLength() > 0)
                            {
                                result += sentence[0].GetString();
                            }
                        }
                        return result;
                    }
                }

                return text;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Translation error: {ex.Message}");
                return text;
            }
        }
    }
}