# Side Button Translate

A lightweight Windows desktop translation utility triggered by your mouse side button. Select text in any application, click the configured mouse side button, and view instant dictionary definitions, synonym comparisons, or streaming LLM translations in a minimalist floating popup.

Supported Language:

- **Simplified Chinese**
- **Traditional Chinese**
- **English**
- **Japanese**
- **Spanish**
- **French**
- **German**

Before using the software, you need to set **"My Language (A)" and "Second Language (B),"** and **configure the LLM service yourself** (multiple presets are provided, and other OpenAI-compatible API formats are also supported).

The entire application interface automatically switches to match **My Language (A)**.

## Features

![llmtranslate](E:\projects\side-button-translate\demo-img\llmtranslate.png)

Selected text in **My Language (A)** translates to **Second Language (B)**, and vice versa. For **sentences & phrases**, streamed in real time via any OpenAI-compatible `/chat/completions` API.

![synonym](E:\projects\side-button-translate\demo-img\synonym.png)

**A-Language (My Language) Single Words**: Queries the LLM for multiple B-language candidates with concise usage/nuance explanations (cached locally for instant repeat lookups).

![dictionary](E:\projects\side-button-translate\demo-img\dictionary.png)

**B-Language (Second Language) Single Words**: Looked up via a fast 3-tier dictionary pipeline first (local offline binary index → local cache → online dictionary APIs), falling back to the LLM only when no dictionary entry is found.

![mixlang](E:\projects\side-button-translate\demo-img\mixlang.png)

Any language outside A and B automatically translates into **My Language (A)**.

## LLM Service

This software does not provide LLM services; you should configure your own API KEY.

**LLM Presets**: Built-in presets for DeepSeek, OpenAI, Zhipu GLM, DashScope (Qwen), SiliconFlow, OpenRouter, plus custom providers.

## Quick Start

### Prerequisites
- Windows 10 / 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (with Windows Desktop runtime)
- Python 3 (optional, for building the offline dictionary)

### Build & Run
```powershell
dotnet build SideButtonTranslate.sln -c Release
dotnet run --project src/SideButtonTranslate/SideButtonTranslate.csproj -c Release
```

### Build Optional Offline Dictionary (`dict.bin`)
To enable sub-millisecond offline En↔Zh dictionary lookups (from open-source ECDICT and CC-CEDICT):
```powershell
python scripts/build_dict.py
```
This writes `%LocalAppData%\SideButtonTranslate\dict.bin`.
