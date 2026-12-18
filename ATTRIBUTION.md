# Attribution: PocketTTS commander voice

OVERWATCH speaks commander lines with Pocket TTS, running in a separate helper program
(`pockettts\pockettts-helper.exe`). The model and voices are NOT in this repository; they are
downloaded by `tools/fetch-pockettts.ps1` and shipped only in the release package.

## Model: Pocket TTS by Kyutai (CC BY 4.0)
- Pocket TTS, (c) Kyutai, https://github.com/kyutai-labs/pocket-tts , model card https://huggingface.co/kyutai/pocket-tts
- Licensed under Creative Commons Attribution 4.0 International (https://creativecommons.org/licenses/by/4.0/).
- GGUF conversion by Serveurperso: https://huggingface.co/Serveurperso/pocket-tts-GGUF (CC BY 4.0, revision b5a0115aee9658c110d747debb03edd548c4b9c7).
  File used: `pocket-tts-english_2026-09-Q4_K_M.gguf` (4-bit quantisation of the Kyutai weights; a modified form of the model).
- Kyutai's prohibited-use terms apply: no voice impersonation or cloning without consent, no deceptive content.
  OVERWATCH uses only the ready-made voices below. It never clones any voice.

## Runner: pockettts.cpp (MIT)
- https://github.com/ServeurpersoCom/pockettts.cpp , commit 0faec4668fb40dc363685d75343d5f9f5f08c978, MIT licence.
- Includes ggml (MIT), cpp-httplib (MIT) and yyjson (MIT), all vendored in that repository.
- `helper/pockettts-helper.cpp` (this repository) is a thin HTTP wrapper over it; `helper/threads.patch` adds a CPU thread cap.

## Voices shipped (ready-made English voices, 19)
Voice embeddings from https://huggingface.co/kyutai/tts-voices . Names are Kyutai's.
| Voice | Source in tts-voices | Licence |
|---|---|---|
| alba | alba-mackenna (voice actor Alba MacKenna) | CC BY 4.0 |
| anna, azelma, charles, eponine, eve, fantine, george, jane, mary, michael, paul, vera | vctk (Voice Cloning Toolkit, Univ. of Edinburgh) | CC BY 4.0 |
| bill_boerst, caro_davy, peter_yearsley, stuart_bell | voice-zero (LibriVox readers) | CC0 |
| javert, marius | voice-donations (Unmute voice donations) | CC0 |

## Voices NOT shipped
- `jean` (EARS dataset) and `cosette` (Expresso dataset): CC BY-NC 4.0, non-commercial. Removed from the shipped voices file.
- `giovanni`, `lola`, `juergen`, `rafael`, `estelle`: not English. Removed.
The fetch script rewrites the voices file with only the 19 voices above and checks its sha256.
