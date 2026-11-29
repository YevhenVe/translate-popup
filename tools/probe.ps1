# Dev helper: which Google Translate endpoints answer right now (status code + start of body).
$ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36"
$q = [uri]::EscapeDataString("Hello world. How are you?")
$urls = @(
  "https://translate.googleapis.com/translate_a/single?client=gtx&sl=en&tl=ru&dt=t&dj=1&q=$q",
  "https://translate.google.com/translate_a/single?client=gtx&sl=en&tl=ru&dt=t&dj=1&q=$q",
  "https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=en&tl=ru&q=$q",
  "https://translate.googleapis.com/translate_a/t?client=dict-chrome-ex&sl=en&tl=ru&q=$q",
  "https://translate.google.com/m?sl=en&tl=ru&hl=en&q=$q"
)
foreach ($u in $urls) {
  try {
    $r = Invoke-WebRequest -UseBasicParsing -UserAgent $ua -Uri $u -TimeoutSec 10
    $body = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    $m = [regex]::Match($body, 'result-container">([^<]*)')
    $snippet = if ($m.Success) { "result-container: " + $m.Groups[1].Value } else { $body.Substring(0, [Math]::Min(160, $body.Length)) }
    "$($r.StatusCode)  $u`n     $snippet"
  } catch {
    "$($_.Exception.Response.StatusCode.value__)  $u"
  }
}
