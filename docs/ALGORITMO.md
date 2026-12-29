# Cómo decide DJ Audio Check

Dos pruebas independientes sobre la canción entera, en una sola lectura.

## 1. Corte de agudos (`Spectrum.cs`)

Los codificadores eliminan los agudos por encima de una frecuencia que depende de la calidad. Se busca un escalón brusco en dos espectros: el medio del 70 % más fuerte de la canción y el percentil 95 (los momentos con más agudos). De cada escalón se miden la frecuencia, la caída en dB, la anchura y el nivel a cada lado.

Cortes medidos con LAME:

| Calidad | Corte |
|---|---|
| 128 | 16,8 kHz |
| 160 | 17,4 kHz |
| 192 | 18,9 kHz |
| 256 | 19,5-19,7 kHz |
| 320 | 20,1-20,5 kHz |

AAC de 128 (ffmpeg) corta en 17,3 kHz; el AAC de YouTube, en unos 16; Opus, en 20,0-20,2.

## 2. Huella MP3 (`Traces.cs`)

Un MP3 trabaja en bloques de 576 muestras y redondea a cero muchos coeficientes. Si se repite la misma transformada (banco polifásico + MDCT) con la **misma alineación** que usó el codificador, reaparecen esos ceros. Se prueban las 576 alineaciones y se busca una que destaque sola.

- **Score**: cuántas veces sobresale del ruido. En archivos sin MP3 previo no pasó de 5,8 (8,2 en algunos comprimidos que no son MP3). En los falsos detectados va de 7 a 380. Umbrales: 10 basta por sí solo; 7 solo si el corte lo confirma.
- **Depth**: profundidad de la huella, que da idea de la calidad anterior. Medido dentro de MP3 a 320: origen 320 → 0,02-0,20; 256 → 0,04-0,32; 192 → 0,14-0,66; 128 → 0,31-1,3. Por encima de 0,36 se concluye «192 o menos».

Hay una prueba parecida para AAC/OGG (1024 alineaciones), que solo sirve de pista: algunos efectos de estudio dejan rejillas iguales.

La huella se pierde si el audio se remuestreó (44,1 ↔ 48 kHz) o cambió de velocidad. Entonces solo queda el corte.

## 3. Veredicto (`Judge.cs`)

Un archivo sin pérdida es falso si tiene huella MP3 o un corte en seco por debajo de 19,85 kHz con agudos suficientes. Un MP3 o AAC es falso si corta por debajo de lo que corresponde a la calidad que declara y además lo confirma otra huella, el codificador (LAME a 320 siempre conserva hasta 20 kHz) o un nivel de agudos alto.

## 4. ¿Sirve para discoteca? (`Club.cs`)

Usa la calidad **real**, en kbps equivalentes a un MP3 de tasa fija. AAC, OGG y Opus cuentan x1,3 y el MP3 variable x1,15.

| Conclusión | Equivalente |
|---|---|
| Sustituir ya | menos de 170, o ilegible |
| Mejor sustituir | de 170 a 200 |
| Apta | 200 o más |
| Escuchar antes | dudosas, falsas con agudos tan débiles que el corte no es fiable, o más de 3 errores de lectura |

Los límites son un criterio práctico, no una medida de oído. En 680 archivos del banco, ninguno con origen de 256 o más salió para sustituir en MP3, AAC o sin pérdida, y ninguno con origen MP3 de 160 o menos salió «Apta».

## Resultados del banco de pruebas

17 grabaciones de partida (bandas sonoras, producciones propias y muestras de percusión, 45 s de cada una) convertidas a unos 65 tipos de archivo: 1139 en total, de 17 en 17.

**Auténticos: ninguno salió «Falsa».**

| Archivo auténtico | Auténtica | Baja calidad | Dudosa | Falsa |
|---|---|---|---|---|
| WAV, AIFF, ALAC, FLAC | 17 de 17 en cada formato | 0 | 0 | 0 |
| MP3 320 (LAME) | 17 | 0 | 0 | 0 |
| MP3 320 a 48 kHz | 15 | 0 | 2 | 0 |
| MP3 320 (Microsoft) | 13 | 0 | 4 | 0 |
| MP3 V0 · MP3 256 | 16 · 16 | 0 | 1 · 1 | 0 |
| AAC 256 · OGG q5 | 17 · 17 | 0 | 0 | 0 |
| MP3 128 · 160 · 192 | 0 | 17 · 16 · 16 | 0 · 1 · 1 | 0 |

**Falsos**

| Archivo falso | Falsa | Dudosa | Se escapa |
|---|---|---|---|
| MP3 128, 160, 192 o 256 → MP3 320 | 14 en cada caso | 3 | 0 |
| MP3 128 → WAV | 17 | 0 | 0 |
| MP3 192 → WAV | 16 | 1 | 0 |
| MP3 256 → WAV | 17 | 0 | 0 |
| MP3 320 → FLAC | 17 | 0 | 0 |
| MP3 320 → WAV | 11 | 6 | 0 |
| MP3 V0 → WAV | 12 | 0 | 5 |
| MP3 128 → AAC 256 | 17 | 0 | 0 |
| AAC 128 (YouTube) → MP3 320 | 13 | 4 | 0 |
| Opus (YouTube) a 48 kHz → MP3 320 | 0 | 11 | 6 |
| Opus 160 → WAV | 0 | 17 | 0 |
| Opus 160 → MP3 320 a 44,1 kHz | 0 | 0 | 17 |
| AAC 256 → MP3 320 | 0 | 1 | 16 |
| AAC 256 → WAV | 0 | 0 | 17 |
| OGG q5 → MP3 320 | 4 | 2 | 11 |
| WAV de CD inflado a 96 kHz | 0 | 7 | 10 |

Los umbrales se ajustaron con este mismo banco, así que en canciones muy distintas los aciertos pueden variar. Conviene ampliarlo con más música.

## Velocidad

En un portátil con Ryzen 5 5600H: 60 canciones enteras de unos 4 minutos en 11 s, y el banco completo de 1139 fragmentos en 82 s.
