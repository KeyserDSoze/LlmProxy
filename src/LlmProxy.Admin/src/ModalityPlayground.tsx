import { FormEvent, useEffect, useMemo, useRef, useState } from 'react'
import { testModality, type BackgroundJob, type ModalityTestResponse } from './api'
import type { Model } from './types'

export type PlaygroundModality = 'image' | 'speech' | 'music' | 'transcription' | 'embedding'

type Spec = { title: string; endpoint: string; surface: string; noun: string }

const specs: Record<PlaygroundModality, Spec> = {
  image: { title: 'Image generation test', endpoint: 'POST /v1/images/generations', surface: 'ImageGeneration', noun: 'image' },
  speech: { title: 'Text to speech test', endpoint: 'POST /v1/audio/speech', surface: 'SpeechSynthesis', noun: 'speech' },
  music: { title: 'Song generation test', endpoint: 'POST /v1/audio/songs', surface: 'MusicGeneration', noun: 'music' },
  transcription: { title: 'Speech to text test', endpoint: 'POST /v1/audio/transcriptions', surface: 'AudioTranscription', noun: 'transcription' },
  embedding: { title: 'Embeddings test', endpoint: 'POST /v1/embeddings', surface: 'Embedding', noun: 'embedding' }
}

type Shown = { summary: ModalityTestResponse; imageUrl?: string; audioUrl?: string; lines: string[] }

const asDataUrl = (file: File) => new Promise<string>((resolve, reject) => {
  const reader = new FileReader()
  reader.onload = () => resolve(String(reader.result).replace(/^data:[^;,]*/, 'data:audio/' + (file.name.split('.').pop() || 'wav').toLowerCase()))
  reader.onerror = () => reject(new Error('The voice sample could not be read.'))
  reader.readAsDataURL(file)
})

/** One test form per kind of model. `models` are the ones that can take requests right now. */
export default function ModalityPlayground({ modality, models }: { modality: PlaygroundModality; models: Model[] }) {
  const spec = specs[modality]
  const [model, setModel] = useState('')
  const [prompt, setPrompt] = useState('A small red lighthouse on a rocky coast at sunrise')
  const [size, setSize] = useState('512x512')
  const [speechText, setSpeechText] = useState('Hello from LlmProxy. This is a speech test.')
  const [voice, setVoice] = useState('af_heart')
  const [instructions, setInstructions] = useState('')
  const [reference, setReference] = useState<File | null>(null)
  const [referenceText, setReferenceText] = useState('')
  const [format, setFormat] = useState('wav')
  const [songTitle, setSongTitle] = useState('Evening Tide')
  const [songStyle, setSongStyle] = useState('warm acoustic pop, 90 BPM, soft female vocal')
  const [songLyrics, setSongLyrics] = useState('[Verse]\nThe lights come on along the shore\n[Chorus]\nCarry me home on the evening tide')
  const [songDuration, setSongDuration] = useState(30)
  const [songFormat, setSongFormat] = useState('mp3')
  const [file, setFile] = useState<File | null>(null)
  const [language, setLanguage] = useState('')
  const [inputs, setInputs] = useState('LlmProxy routes requests to local models.\nA second sentence to embed.')
  const [running, setRunning] = useState(false)
  const [job, setJob] = useState<BackgroundJob | null>(null)
  const abort = useRef<AbortController | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [shown, setShown] = useState<Shown | null>(null)

  useEffect(() => {
    if (!models.some(item => item.publicName === model)) setModel(models[0]?.publicName ?? '')
  }, [models, model])
  // Object URLs for media are released when the result is replaced or the tab is left.
  useEffect(() => () => {
    if (shown?.imageUrl) URL.revokeObjectURL(shown.imageUrl)
    if (shown?.audioUrl) URL.revokeObjectURL(shown.audioUrl)
  }, [shown])
  useEffect(() => { setShown(null); setError(null) }, [modality])
  // Each speech family names its voices differently; a Qwen3-TTS repository says which variant it is.
  const provider = models.find(item => item.publicName === model)?.providerModelName ?? ''
  const designsVoice = /voicedesign/i.test(provider)
  const clonesVoice = /qwen3-tts/i.test(provider) && /base/i.test(provider)
  useEffect(() => { setVoice(/qwen3-tts/i.test(provider) ? (/customvoice/i.test(provider) ? 'ryan' : 'default') : 'af_heart') }, [provider])

  const inputLines = useMemo(() => inputs.split('\n').map(line => line.trim()).filter(Boolean), [inputs])

  async function run(event: FormEvent) {
    event.preventDefault()
    setRunning(true); setError(null); setShown(null); setJob(null)
    abort.current = new AbortController()
    try {
      if (modality === 'image') {
        const summary = await testModality('images', { model, prompt, n: 1, size, response_format: 'b64_json' })
        const first = (JSON.parse(summary.text ?? '{}') as { data?: { b64_json?: string; url?: string }[] }).data?.[0]
        const imageUrl = first?.b64_json ? `data:image/png;base64,${first.b64_json}` : first?.url
        setShown({ summary, imageUrl, lines: [] })
      } else if (modality === 'speech') {
        const ref_audio = reference ? await asDataUrl(reference) : undefined
        const summary = await testModality('speech', { model, input: speechText, voice, response_format: format,
          instructions: instructions.trim() || undefined, ref_audio, ref_text: ref_audio && referenceText.trim() ? referenceText.trim() : undefined })
        setShown({ summary, audioUrl: summary.blob ? URL.createObjectURL(summary.blob) : undefined,
          lines: summary.blob ? [`${summary.contentType || 'audio'} · ${(summary.blob.size / 1024).toFixed(1)} KiB`] : [summary.text ?? ''] })
      } else if (modality === 'music') {
        const summary = await testModality('songs', { model, title: songTitle.trim() || undefined, style: songStyle, lyrics: songLyrics.trim() || undefined,
          duration: songDuration, response_format: songFormat }, abort.current.signal, setJob)
        setShown({ summary, audioUrl: summary.blob ? URL.createObjectURL(summary.blob) : undefined,
          lines: summary.blob ? [`${summary.contentType || 'audio'} · ${(summary.blob.size / 1024).toFixed(1)} KiB`] : [summary.text ?? ''] })
      } else if (modality === 'transcription') {
        if (!file) throw new Error('Choose an audio file first.')
        const form = new FormData()
        form.append('model', model)
        form.append('file', file, file.name)
        if (language.trim()) form.append('language', language.trim())
        const summary = await testModality('transcriptions', form)
        const parsed = JSON.parse(summary.text ?? '{}') as { text?: string }
        setShown({ summary, lines: [parsed.text ?? summary.text ?? ''] })
      } else {
        const summary = await testModality('embeddings', { model, input: inputLines.length === 1 ? inputLines[0] : inputLines })
        const parsed = JSON.parse(summary.text ?? '{}') as { data?: { embedding?: number[] | string }[]; usage?: { prompt_tokens?: number } }
        const vectors = parsed.data ?? []
        const first = vectors[0]?.embedding
        const dimensions = Array.isArray(first) ? first.length : null
        setShown({ summary, lines: [
          `${vectors.length} vector${vectors.length === 1 ? '' : 's'}${dimensions ? ` · ${dimensions} dimensions` : ''}${parsed.usage?.prompt_tokens != null ? ` · ${parsed.usage.prompt_tokens} prompt tokens` : ''}`,
          Array.isArray(first) ? `first vector: [${first.slice(0, 8).map(value => value.toFixed(4)).join(', ')}, …]` : ''
        ].filter(Boolean) })
      }
    } catch (failure) {
      if (!(failure instanceof DOMException && failure.name === 'AbortError')) setError(failure instanceof Error ? failure.message : String(failure))
      else setError('Canceled.')
    } finally { setRunning(false); setJob(null); abort.current = null }
  }

  const empty = models.length === 0
  return <div className="gridTwo">
    <section className="panel formPanel">
      <div className="panelTitle tuningTitle"><h2>{spec.title}</h2><span>{spec.endpoint} · routed</span></div>
      <form onSubmit={run}>
        <label>Active {spec.noun} model<select aria-label={`Active ${spec.noun} model`} value={model} onChange={event => setModel(event.target.value)} required>
          {empty && <option value="">No active {spec.noun} models: start one in its own workspace</option>}
          {models.map(item => <option key={item.id} value={item.publicName}>{item.publicName}</option>)}
        </select></label>
        {modality === 'image' && <>
          <label>Prompt<textarea aria-label="Image prompt" value={prompt} onChange={event => setPrompt(event.target.value)} rows={4} required /></label>
          <label>Size<select aria-label="Image size" value={size} onChange={event => setSize(event.target.value)}>
            {['512x512', '768x768', '1024x1024'].map(value => <option key={value}>{value}</option>)}</select></label>
        </>}
        {modality === 'speech' && <>
          <label>Text<textarea aria-label="Text to speak" value={speechText} onChange={event => setSpeechText(event.target.value)} rows={4} maxLength={4096} required /></label>
          <label>Voice<input aria-label="Voice" value={voice} onChange={event => setVoice(event.target.value)} required /></label>
          <label>{designsVoice ? 'Voice description' : 'Style instructions (optional)'}
            <textarea aria-label="Voice instructions" value={instructions} onChange={event => setInstructions(event.target.value)} rows={2} maxLength={2000}
              required={designsVoice} placeholder="An elderly man, hoarse and ironic" /></label>
          {clonesVoice && <>
            <label>Voice sample (1–60 s, at most 3 MB)<input aria-label="Voice sample" type="file" accept="audio/*,.wav,.mp3,.flac,.ogg" required
              onChange={event => setReference(event.target.files?.[0] ?? null)} /></label>
            <label>What the sample says (optional, better likeness)<input aria-label="Voice sample transcript" value={referenceText} maxLength={2000}
              onChange={event => setReferenceText(event.target.value)} /></label>
          </>}
          <label>Format<select aria-label="Audio format" value={format} onChange={event => setFormat(event.target.value)}>
            {['wav', 'mp3'].map(value => <option key={value}>{value}</option>)}</select></label>
        </>}
        {modality === 'music' && <>
          <label>Title (optional)<input aria-label="Song title" value={songTitle} maxLength={200} onChange={event => setSongTitle(event.target.value)} /></label>
          <label>Style<textarea aria-label="Song style" value={songStyle} onChange={event => setSongStyle(event.target.value)} rows={2} maxLength={2000} required /></label>
          <label>Lyrics (empty for an instrumental)<textarea aria-label="Song lyrics" value={songLyrics} onChange={event => setSongLyrics(event.target.value)} rows={6} maxLength={10000} /></label>
          <label>Duration (seconds)<input aria-label="Song duration" type="number" min={10} max={600} value={songDuration} onChange={event => setSongDuration(Number(event.target.value))} required /></label>
          <label>Format<select aria-label="Song format" value={songFormat} onChange={event => setSongFormat(event.target.value)}>
            {['mp3', 'wav', 'flac', 'opus'].map(value => <option key={value}>{value}</option>)}</select></label>
        </>}
        {modality === 'transcription' && <>
          <label>Audio file<input aria-label="Audio file" type="file" accept="audio/*,.wav,.mp3,.m4a,.ogg,.flac,.webm" onChange={event => setFile(event.target.files?.[0] ?? null)} required /></label>
          <label>Language (optional)<input aria-label="Language" value={language} placeholder="en" onChange={event => setLanguage(event.target.value)} /></label>
        </>}
        {modality === 'embedding' && <label>Texts (one per line)
          <textarea aria-label="Texts to embed" value={inputs} onChange={event => setInputs(event.target.value)} rows={6} required /></label>}
        <div className="actions"><button className="primary" disabled={!model || running || (modality === 'embedding' && inputLines.length === 0)}>
          {running ? 'Running…' : `Run ${spec.noun} test`}</button>
          {running && modality === 'music' && <button type="button" className="secondary" onClick={() => abort.current?.abort()}>Cancel</button>}</div>
      </form>
    </section>
    <section className="panel">
      <div className="panelTitle"><h2>Result</h2></div>
      {error && <div className="error" role="alert">{error}</div>}
      {!error && !shown && <p className="muted" role="status">{running
        ? job ? `Background job ${job.status} · ${Math.round(job.elapsed_seconds)} s. A song takes a few minutes; you can cancel it.` : 'Waiting for the model…'
        : 'Run a test to see the answer here.'}</p>}
      {shown && <div className="stack" role="status">
        <p><strong>HTTP {shown.summary.status}</strong> · {shown.summary.latencyMilliseconds} ms{shown.summary.requestId ? <> · <span className="mono">{shown.summary.requestId}</span></> : null}</p>
        {shown.imageUrl && <img alt="Generated image" src={shown.imageUrl} style={{ maxWidth: '100%', borderRadius: 8 }} />}
        {shown.audioUrl && <audio controls src={shown.audioUrl} aria-label={modality === 'music' ? 'Generated song' : 'Generated speech'} />}
        {shown.lines.map((line, index) => <p key={index} className="mono" style={{ whiteSpace: 'pre-wrap' }}>{line}</p>)}
      </div>}
    </section>
  </div>
}
