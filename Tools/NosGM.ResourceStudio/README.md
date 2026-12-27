# NosGM ResourceStudio

Aplicación local para explorar una copia de un archivo de NosTale y exportar cambios. Funciona fuera de la solución .NET y del servidor. Para comparar dos versiones de un archivo también está disponible [ResourceExplorer](../NosGM.ResourceExplorer/README.md).

## Inicio en Windows

1. Instala Python 3.11 o posterior con Tcl/Tk y el navegador que prefieras.
2. Consigue [TaleTool](https://github.com/imxeno/taletool/releases) por separado. Usa un ejecutable de confianza. Para reproducir la interfaz de comandos de referencia, compila la revisión indicada al final.
3. Abre PowerShell en esta carpeta y ejecuta el siguiente comando ajustando la ruta del ejecutable.

```powershell
py -3 studio.py --tool "C:\Herramientas\taletool.exe"
```

Se abrirá el selector de archivos y, después de la extracción, el navegador. También puedes pasar la ruta del archivo directamente. Si taletool está en PATH, omite la opción --tool.

```powershell
py -3 studio.py "D:\NosTale\NostaleData\NSmpData.NOS"
```

En Linux o macOS usa python3 en lugar de py -3. Con un archivo indicado en la línea de comandos no hace falta Tk. Si el navegador no se abre, copia la URL de la consola al navegador del mismo equipo. No compartas la URL de sesión.

## Flujo de trabajo

- Trabaja con archivos propios o autorizados y de confianza. El proceso externo recibe una copia temporal. Reserva espacio para varias extracciones y las versiones anteriores. El proceso no está aislado del sistema operativo.
- Descarga el original como respaldo. Filtra por nombre o ID. La lista muestra hasta 1000 coincidencias. Extrae entradas individuales o exporta sus conversiones.
- En NSmpData, NSppData, NSipData y NS4BbData puedes ver sprites, incluidos los de monstruos y personajes. La secuencia muestra los PNG consecutivos, sin interpretar los tiempos del juego. En texturas NStpData, NStpeData y NStpuData revisa cada nivel por separado. El pincel y el borrador editan píxeles. El navegador y el formato final pueden alterar transparencia o precisión del color.
- NStcData muestra la cuadrícula de celdas en PNG de solo lectura. Mapas NStuData, geometría, alturas, animaciones y efectos compatibles se editan como JSON. No hay renderizado 3D. Los manifiestos de sprites y texturas son de solo lectura. Las demás entradas que TaleTool logre extraer, incluidas las de snd.pck, se pueden descargar en bruto.
- Guarda cada edición en la copia antes de cambiar de recurso. El límite por edición es 16 MiB. Deshacer restaura la última entrada guardada. Al reconstruir, una segunda extracción debe coincidir en rutas y SHA-256 de cada entrada con la carpeta de trabajo. La comprobación no garantiza igualdad del contenedor original ni compatibilidad con el cliente. Un archivo fragmentado se puede inspeccionar por separado, pero la reconstrucción binaria se limita a nombres sin sufijo de fragmento.
- Descarga la copia verificada antes de detener el programa con Ctrl+C. El cierre normal elimina los temporales. Para restaurar la sesión inicial basta con volver a abrir el original. No se instalan archivos, no se aplican parches y no se modifica el directorio del cliente. No subas recursos del juego al repositorio.

## Pruebas

```powershell
py -3 -m unittest -v
```

Las pruebas locales usan datos sintéticos y un sustituto del conversor. Con taletool en PATH se ejecuta además test_real_archive, que genera un contenedor sintético y comprueba su reconstrucción con la CLI real. Para una prueba visual usa una copia autorizada de un archivo, edita un píxel, guarda, deshaz, reconstruye y compara la extracción. La compatibilidad con el cliente 0.9.3.3256 está pendiente de validación.

## Dependencia externa

Interfaz basada en la documentación de [imxeno/taletool, revisión e4310cd](https://github.com/imxeno/taletool/tree/e4310cd89fa700f273303e6b2bc6f7103ad8b5a1), AGPL-3.0-or-later. No se incluyen código ni binarios de TaleTool. La CLI puede cambiar. Para instalar esa revisión con los requisitos de compilación del proyecto original, usa el siguiente comando.

```powershell
cargo install --locked --git https://github.com/imxeno/taletool.git --rev e4310cd89fa700f273303e6b2bc6f7103ad8b5a1 taletool
```
