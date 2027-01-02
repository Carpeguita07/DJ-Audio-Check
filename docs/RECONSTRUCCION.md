# Cómo reconstruye las canciones

Código: `src/Core/Rebuilder.cs`. Ventana: `src/App/MainWindow.Rebuild.cs`.

## Qué hace y qué no

Al comprimir, los agudos por encima de cierto punto se borran. No están en el archivo y **nadie puede recuperarlos tal como eran**. Lo que sí se puede es crear unos que encajen con el resto de la canción. Eso hace una red neuronal entrenada con música y sus versiones comprimidas.

Por eso:

- El resultado se marca siempre en las etiquetas del archivo (`Rebuilder.Tag`) y el analizador lo reconoce: «Dudosa», «Reconstruida con IA», «Escuchar antes». No quites esa marca: sin ella, el programa daría por buena su propia imitación.
- No se escribe nunca encima del original.
- La aplicación ofrece primero «Buscar original», que es la única forma de tener la canción de verdad. No descarga música: abre la búsqueda de las tiendas en el navegador.

## El modelo

**Apollo**, de Kai Li y Yi Luo ([código](https://github.com/JusperLee/Apollo), [artículo](https://arxiv.org/abs/2409.08514)). Está hecho justo para esto: música dañada por MP3, a 44,1 kHz. Licencia CC BY-SA 4.0, ver `terceros/LICENCIA-apollo.txt`.

Otros que se miraron:

| Modelo | Por qué no |
|---|---|
| A2SB (NVIDIA) | Licencia solo para investigación, y más de 2 GB por modelo |
| AudioSR | Vuelve a generar el sonido entero, también lo que estaba bien. Modelo mucho más grande |
| UniverSR | Según su documentación solo aprovecha hasta 12 kHz de la entrada. No se ha medido aquí |
| Copiar los medios hacia arriba, sin IA | Medido: más error que Apollo (9,5 dB frente a 6,4 a 128 kbps) |

Una [comparación independiente](https://github.com/zbitouzakaria/grooveback) con 50 canciones también da ganador a Apollo frente a A2SB y AudioSR.

## Pasos

1. ffmpeg descodifica la canción a 44,1 kHz en coma flotante.
2. La red (`Network.cs`) la recorre en trozos de 4 s. Se descartan 0,6 s a cada lado, más de lo que la red alcanza a mirar, así que no hay costuras.
3. **De la red solo se usa lo que queda por encima del corte**: `salida = original + agudos(red − original)`, con un filtro de fase lineal. Apollo tal cual retoca también los graves y medios, y los aleja del original. Así, lo que estaba bien se queda igual.
4. La zona la da `Rebuilder.Plan`. Por encima del corte se usa siempre la red. En los MP3 con corte alto (160-192) hay una zona dudosa entre 15,6 kHz y el corte: unas canciones la traen destrozada y otras casi intacta. Ahí `Gate` compara cada 12 ms la energía que queda con la que propone la red, y solo usa la red si faltan de 2 a 6 dB o más. Con una regla fija, algunas canciones de 192 salían peor que sin tocar. A 128 o menos se empieza antes, en 14,5 kHz como mucho, porque ese último tramo llega lleno de huecos.
5. Si algún pico pasa del máximo, se baja el volumen de toda la canción por igual.
6. Se guarda en MP3 a 320, WAV, FLAC o AIFF (24 bits), con las etiquetas del original y su portada, menos en WAV, que no la admite. Para el MP3 se deja algo más de margen en los picos, porque al comprimir suben un poco. Formato y carpeta se recuerdan en `%AppData%\DJ Audio Check\ajustes.json` (`RebuildSettings.cs`).

Se calcula con la tarjeta gráfica (DirectML, vale cualquiera con DirectX 12). Si falla o va más lenta que el procesador, sigue con el procesador. Para probar sin gráfica: variable `DJAC_SIN_GPU=1`.

La red va en piezas que se ejecutan una detrás de otra, y las seis capas comparten las mismas dos piezas con distintos pesos. El resultado es el mismo que con la red entera, pero hacía falta por dos motivos:

- Si la gráfica pasa más de 2 segundos en un solo encargo, Windows cree que se ha colgado y la reinicia (suceso 4101 de `Display` en el Visor de eventos). Con la red entera pasaba en un portátil sin enchufar, porque la gráfica se limita sola. Ahora el encargo más largo dura 0,7 s en ese caso. Si una gráfica pasa de 1,2 s, se usa el procesador.
- Cada pieza abierta reserva su propia memoria. Con un archivo por capa no cabía en 4 GB.

`DirectML.dll` se copia a mano en `Core.csproj`. Sin ella se carga la de Windows, demasiado antigua, y todo va al procesador sin avisar.

## Resultados

Medido con 17 fragmentos de 20 s de canciones reales: se comprimen, se reconstruyen con la aplicación y se comparan con el original. «Error» es cuánto se aleja el volumen de cada franja de 250 Hz entre 16 y 20 kHz, momento a momento.

| Archivo | Error antes | Error después | Peor canción después | Volumen de los agudos frente al original |
|---|---|---|---|---|
| MP3 128 (17) | 21,4 dB | 5,8 dB | 12,1 dB | −2,5 dB (±2,0) |
| MP3 160 (17) | 18,7 dB | 5,7 dB | 11,5 dB | −2,1 dB (±1,6) |
| MP3 192 (17) | 13,3 dB | 5,5 dB | 8,6 dB | −1,3 dB (±1,6) |
| Falsos 320 y WAV sacados de 128 (8 archivos de 4 canciones) | 32,9 dB | 4,5 dB | 6,2 dB | −2,0 dB (±1,7) |

Por debajo de 14 kHz la diferencia con el archivo de partida es de −74 dB o menos: inaudible.

Lo que esto significa y lo que no:

- El brillo vuelve al nivel y al ritmo que tocan, pero **no es la misma onda**. Un error de unos 6 dB es «se parece mucho», no «es igual».
- A 192 kbps, 15 de las 17 mejoran y 2 quedan algo peor que sin tocar. Eran las que menos daño tenían. Una de ellas casi no tiene agudos.
- Son medidas, no una prueba de escucha con personas.
- Lo que el MP3 estropeó por debajo del corte (platos borrosos, por ejemplo) sigue igual.

Tiempo para un trozo de 4 s (2,8 útiles) de un canal: GTX 1650, 0,8 s; gráfica integrada AMD, 2,6 s; procesador Ryzen 5 5600H, 4,4 s. Con la GTX 1650, una canción de 4 minutos en estéreo tarda algo menos de 3 minutos; solo con procesador, unos 12. Con el portátil sin enchufar, la misma gráfica tarda unos 3 s por trozo: casi cuatro veces más.

Para repetir la medida: `djcheck -ffmpeg terceros\ffmpeg.exe -reconstruir terceros\modelo SALIDA archivos...` y comparar con los originales.
