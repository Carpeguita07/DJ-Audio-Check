# DJ Audio Check

Programa para Windows que dice si tus canciones tienen de verdad la calidad que prometen antes de pincharlas. Detecta, por ejemplo, un MP3 «a 320» que en realidad salió de uno de 128, o un WAV hecho a partir de un MP3, y te lo demuestra con el espectrograma.

![Ventana del programa](docs/img/ventana.png)

## Instalar

**Solo necesitas un archivo: el instalador `.exe`.** No hace falta descargar el repositorio, que contiene el código para programadores.

1. Descarga **[DJAudioCheck-win-Setup.exe](https://github.com/Carpeguita07/DJ-Audio-Check/releases/latest/download/DJAudioCheck-win-Setup.exe)**.
2. Ábrelo. Se instala solo, crea un acceso directo en el escritorio y arranca.

Windows puede enseñar el aviso «Windows protegió su PC», porque el programa no lleva una firma digital de pago. Pulsa **Más información → Ejecutar de todas formas**. Solo pasa la primera vez.

Funciona en Windows 10 y 11 de 64 bits. No hay que instalar nada más, y después puedes borrar el `.exe` descargado.

El instalador no aparece entre los archivos de esta página porque GitHub no admite ahí archivos tan grandes. Está en [Releases](https://github.com/Carpeguita07/DJ-Audio-Check/releases/latest): en «Assets», coge el que termina en **Setup.exe**.

## Desinstalar

1. Cierra DJ Audio Check.
2. Abre **Inicio → Configuración → Aplicaciones**, busca **DJ Audio Check** y pulsa **Desinstalar**.

Tus canciones no se tocan. Puede quedar una carpeta pequeña con los resultados guardados: para borrarla, pulsa **Windows + R**, escribe `%AppData%` y elimina la carpeta `DJ Audio Check`.

## Actualizaciones

No tienes que hacer nada. El programa busca versiones nuevas al abrirse y cada tres horas, las descarga y las instala cuando lo cierras. Si no quieres esperar, pulsa el botón azul «Versión X lista: reiniciar».

## Usar

1. Arrastra a la ventana canciones o carpetas enteras (también mira las subcarpetas). Puedes soltar miles a la vez.
2. Espera a que termine. Puedes pausar, detener o ir mirando resultados mientras tanto.
3. Pulsa una canción para ver su espectrograma y la explicación.

| Resultado | Qué significa | Qué hacer |
|---|---|---|
| **Auténtica** | Su calidad corresponde a la que dice tener | Nada |
| **Falsa** | Dice tener más calidad de la que tiene | Consíguela de otra fuente |
| **Dudosa** | Hay indicios, pero no una prueba | Mira el espectrograma y escúchala |
| **Baja calidad** | No engaña, pero ya declara poca calidad (por ejemplo, MP3 de 128 o 192) | Mejor buscar otra versión |
| **Con error** | El archivo está dañado o no es audio | Descárgala de nuevo |

### ¿Sirve para discoteca?

Es una conclusión aparte, que valora **cómo va a sonar** y no si el archivo engaña. Encima de la lista verás cuántas conviene sustituir, y puedes pulsar cada ficha para ver solo esas canciones. Se combina con el otro filtro: por ejemplo, las falsas que aun así son aptas.

| Conclusión | Qué significa |
|---|---|
| **Sustituir ya** | Por debajo de unos 170 kbps reales, o no se puede leer. Se notará en un equipo grande |
| **Mejor sustituir** | Unos 192 kbps reales. Vale para un apuro |
| **Escuchar antes** | No hay datos para asegurarlo, o el archivo tiene errores |
| **Apta** | Calidad suficiente. Puede ser una falsa: un WAV sacado de un MP3 320 no es lo que dice, pero suena bien |

### Reconstruir con IA las que no son aptas

Lo mejor siempre es conseguir la canción original: pulsa **Buscar original** en su ficha y se abrirá tu navegador con la búsqueda en Beatport, Bandcamp o Qobuz.

Si no la encuentras, pulsa **Reconstruir con IA**, en la ficha o para todas a la vez junto a la conclusión. Una red neuronal entrenada con música escucha lo que queda de la canción y crea los agudos que le faltan.

![Una canción de 128 kbps, la misma reconstruida y el original](docs/img/reconstruir.png)

- **Tus archivos no se tocan.** Se crean copias nuevas, con las etiquetas del original.
- **Tú eliges el formato:** MP3 a 320, WAV, FLAC o AIFF (los tres últimos, sin pérdida y a 24 bits). Todos llevan la portada menos el WAV, que no la admite.
- **Y la carpeta:** una «Reconstruidas» junto a cada canción, o siempre la que tú digas. La ventana que sale al pulsar el botón recuerda lo último que elegiste.

  ![Ventana para elegir formato y carpeta](docs/img/formato.png)

- **Lo que estaba bien no cambia.** Solo se rehace la zona alta, la que llegaba cortada o llena de huecos.
- **No es la grabación original.** Lo que se perdió no se puede recuperar: la IA lo imita. Por eso quedan marcadas como «Reconstruida con IA» y conviene escucharlas antes de pincharlas.
- **Tarda.** Con una tarjeta gráfica GTX 1650, algo menos de 3 minutos por canción de 4 minutos. Sin tarjeta gráfica, más de 10. Si es un portátil, enchúfalo: con batería la gráfica va unas cuatro veces más lenta. Puedes seguir usando el programa mientras tanto.
- Solo se ofrece si hay un corte que reparar y la canción dura menos de 20 minutos. No arregla saturación, saltos ni archivos dañados.

Todo se calcula en tu ordenador. Cómo funciona y cómo se ha medido: [docs/RECONSTRUCCION.md](docs/RECONSTRUCCION.md).

### Filtrar la lista

Además de las fichas, hay una barra de filtros. **Se pueden combinar todos**, y «Quitar filtros» los borra de golpe y dice cuántas canciones se ven.

- **Problemas:** dañadas o con errores, con saturación, en mono, 24 bits o alta resolución falsos, en silencio, reconstruidas con IA, o sin ningún problema.
- **Formato:** MP3, WAV, FLAC... Solo salen los que hay en la lista.
- **Dice ser:** los kbps que declara el archivo.
- **Calidad real:** los kbps que tiene de verdad según el análisis.
- **Buscar:** por nombre de canción o de carpeta.

También puedes pulsar el título de una columna para ordenar por ella.

La conclusión valora la calidad técnica del archivo. No juzga la mezcla ni el volumen de la canción.

Más cosas que puede hacer:

- **Guardar prueba**: una imagen con el espectrograma y el veredicto, por si quieres reclamar.
- **Más opciones → Mover las falsas a una carpeta**, para apartarlas de tu colección.
- **Más opciones → Guardar informe para Excel**.
- Tecla **Supr** para quitar canciones de la lista (no borra el archivo). Doble clic para abrir su carpeta.

Formatos: MP3, WAV, FLAC, AIFF, ALAC/M4A, AAC, OGG, OPUS, WMA, APE, WavPack y otros.

Todo se analiza en tu ordenador. El programa no modifica tus canciones ni las envía a ningún sitio; solo se conecta a GitHub para buscar actualizaciones. «Buscar original» abre tu navegador con el nombre de la canción, solo cuando lo pulsas.

## Cómo leer el espectrograma

![Prueba de un MP3 falso](docs/img/prueba.png)

El tiempo va de izquierda a derecha y los agudos están arriba. Al comprimir, un MP3 tira los agudos más altos: cuanto menor es la calidad, más abajo está el corte. Convertirlo después a 320 o a WAV **no los recupera**, así que queda una zona vacía. A la derecha se ve dónde corta cada calidad (128, 160, 192, 256, 320).

Si debajo aparece una gráfica con un **pico rojo**, es la huella que deja el MP3 en el sonido. Un pico aislado indica que el audio ya fue un MP3, aunque el corte no se vea.

## Qué no puede detectar

Ningún programa acierta siempre. Este prefiere decir «Dudosa» antes que acusar sin pruebas. Se le pueden escapar:

- Un AAC de 256 o un Opus de 160 (YouTube) convertido a MP3 320, porque casi no dejan rastro.
- La mayoría de los OGG convertidos.
- Algunas canciones con muy pocos agudos (ambientales, grabaciones antiguas), que suelen quedar como «Dudosa».

Los resultados de las pruebas están en [docs/ALGORITMO.md](docs/ALGORITMO.md).

## Para programadores

La guía para compilar, cambiar y publicar versiones está en [AGENTS.md](AGENTS.md). Sirve igual para una persona que para otra IA.

**Solo para uso personal. Prohibido venderlo, redistribuirlo o usarlo con fines comerciales** sin permiso por escrito del autor. Un DJ puede usarlo para revisar su propia música. Condiciones completas en [LICENSE](LICENSE).

El programa incluye [ffmpeg](https://ffmpeg.org), con licencia GPL v3 ([detalles](terceros/LICENCIA-ffmpeg.txt)), y el modelo [Apollo](https://github.com/JusperLee/Apollo) de Kai Li y Yi Luo, con licencia CC BY-SA 4.0 ([detalles](terceros/LICENCIA-apollo.txt)).
