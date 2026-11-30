# UABE Android

Versão para Android, em fase inicial, do [UABEA](https://github.com/nesrak1/UABEA) de nesrak1: leitura e edição de bundles e ficheiros de assets do Unity.

## O que faz (v0.2)

- Abrir um bundle ou ficheiros de assets (com os respetivos `.resS`/`.resource`)
- Mostrar o conteúdo em tabelas por tipo, com pesquisa
- Abrir recursos: lista o que cada `.resS`/`.resource` contém
- Ver texturas e exportá-las em PNG; exportar áudio, vídeo e texto
- Selecionar vários itens e exportá-los para uma pasta ou ZIP
- Importar texto, dumps `.txt`/`.json` e dados em bruto; substituir ficheiros num bundle
- Guardar num ficheiro novo, com compressão LZ4 opcional para bundles

## Ainda não faz

Importar texturas ou áudio, texturas Crunch ou da Nintendo Switch, fontes, mods (emip), adicionar ou remover assets, ficheiros divididos (`.split0`) e dumps de MonoBehaviour sem árvore de tipos.

## Obter o APK

1. Abre o separador **Actions** do repositório.
2. Escolhe a execução mais recente de **Gerar APK**.
3. Descarrega o artefacto `uabe-android-apk`, extrai o ZIP e instala o APK (Android 7.0 ou superior; tens de permitir a instalação de fontes desconhecidas).

O APK é assinado com uma chave de depuração temporária. Para instalar uma versão mais recente pode ser preciso desinstalar a anterior.

## Aviso

Usa sempre cópias dos ficheiros e respeita os termos e direitos dos jogos que analisas.

## Créditos e licença

Licença MIT. Os ficheiros `Core/AssetContainer.cs`, `Core/AssetImportExport.cs` e `Core/FileTypeDetector.cs`, as bibliotecas `AssetsTools.NET*.dll` e `classdata.tpk` vêm do UABEA (commit 057e2f6), © nesrak1. Ver [LICENSE](LICENSE).
