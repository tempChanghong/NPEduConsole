# MiSans 4.009

Copyright © 2020-2025 Beijing Xiaomi Mobile Software Co.,Ltd. All Rights Reserved.

NPEduConsole uses the original MiSans Regular and MiSans Semibold fonts for Chinese text. The fonts are subject to Xiaomi’s [MiSans Font Intellectual Property License Agreement](LICENSE.pdf). They are not licensed under the application's GPL.

- [Official download page](https://hyperos.mi.com/font/download) and [license](https://hyperos.mi.com/font-download/MiSans字体知识产权许可协议.pdf)
- [MiSans.zip](https://hyperos.mi.com/font-download/MiSans.zip) SHA-256 `B6AA1FC827035922612DF8EDF36E5609BCA1C5441E25CD57572204569B7B81D9`
- `MiSans/otf/MiSans-Regular.otf` SHA-256 `8E9CAA6F34F27C6BAAD1ECF0058CC13E1801EFFF698BC23E6E0B095D9A9ED9CB`
- `MiSans/otf/MiSans-Semibold.otf` SHA-256 `8A194C3E7F6813F73A2C68988BF77483296268416FB0C1D0870338A0B23B8C9A`

When a verified archive is present under .artifacts/misans-4.009/MiSans.zip, the build embeds both unmodified fonts. Retain this notice and the agreement with the application. Do not redistribute standalone font files.

- Set -p:MiSansArchive=<absolute path to MiSans.zip> for offline embedding.
- Set -p:EmbedMiSans=true to download and verify the pinned archive if it is not cached.
- A clean build without either input uses system fonts. Set -p:EmbedMiSans=false to explicitly skip embedding.
