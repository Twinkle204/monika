$ErrorActionPreference = 'Stop'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
$request = [Console]::In.ReadToEnd() | ConvertFrom-Json
$category = New-Object -ComObject SAPI.SpObjectTokenCategory
$category.SetId('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech_OneCore\Voices', $false)
$language = if ($request.voice) { '' } else { 'Language=804' }
$voices = $category.EnumerateTokens($language, '')
$selected = $null
foreach ($voice in $voices) {
    if ($voice.GetDescription().IndexOf([string]$request.voice, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        $selected = $voice
        if ($request.voice -or $voice.GetAttribute('Gender') -eq 'Female') { break }
    }
}
if (-not $selected) { exit 4 }
$synth = New-Object -ComObject SAPI.SpVoice
$audio = New-Object -ComObject SAPI.SpMemoryStream
$synth.AudioOutputStream = $audio
$synth.Voice = $selected
$synth.Rate = $request.rate
$null = $synth.Speak([string]$request.text, 16)
$format = $audio.Format.GetWaveFormatEx()
$pcm = $audio.GetData()
$writer = [IO.BinaryWriter]::new([Console]::OpenStandardOutput())
$writer.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
$writer.Write([int](36 + $pcm.Length))
$writer.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
$writer.Write([int]16)
$writer.Write([int16]$format.FormatTag)
$writer.Write([int16]$format.Channels)
$writer.Write([int]$format.SamplesPerSec)
$writer.Write([int]$format.AvgBytesPerSec)
$writer.Write([int16]$format.BlockAlign)
$writer.Write([int16]$format.BitsPerSample)
$writer.Write([Text.Encoding]::ASCII.GetBytes('data'))
$writer.Write([int]$pcm.Length)
$writer.Write([byte[]]$pcm)
$writer.Dispose()
