# UABE Android

Versão para Android, em fase inicial, do [UABEA](https://github.com/nesrak1/UABEA) de nesrak1: leitura e edição de bundles e ficheiros de assets do Unity.

## O que faz (v0.5)

- Abrir um bundle ou ficheiros de assets (com os respetivos `.resS`/`.resource`)
- Tabelas por tipo, com pesquisa e seleção múltipla; abre também os recursos
- **Pesquisa no conteúdo**: procura um texto nos nomes e dados de todos os assets
- Texturas: ver, exportar em PNG e **substituir por PNG/JPG** com conversão automática (RGBA32, DXT1/5, BC4/5/7, ETC/ETC2, ASTC; avisos de qualidade e tamanho)
- Texto e fontes: exportar e substituir (TTF/OTF)
- **Modelos 3D**: pré-visualização (arrastar para rodar), exportar em **GLB** e **OBJ**
- **Duplicar** (`yamal` → `yamal1`) e **adicionar** texturas, texto e fontes, com registo na lista interna do bundle
- Adicionar ficheiros a um bundle
- **Aba Tabelas**: editor de tabelas em grelha para os TextAsset do jogo (CSV, texto, `StarPlayerAppearance`, `GlobalTables`): editar células, **copiar linha**, **nova linha**, apagar, procurar e guardar de volta
- **Importar modelo** (.obj ou .glb) para um Mesh rígido (cabeças), com tangentes calculadas
- **Duplicar com componentes**: copia o GameObject com Transform, renderizador, scripts e (opcional) a malha
- **Onde é usado?**: lista os assets que apontam para o asset aberto
- **DLL do jogo**: lê as DLL geradas (Cpp2IL/Il2CppDumper) e mostra classes, campos e métodos
- Guardar com **verificação**: o ficheiro gravado é reaberto e comparado; avisa se faltar espaço; avisa antes de perder alterações
- Limpa ficheiros temporários no arranque; usa disco em vez de memória nos bundles grandes
- Testes automáticos no GitHub (abrir, alterar, guardar, reabrir) com bundles Unity reais

## Ainda não faz

Importar áudio ou vídeo, importar modelos com ossos ou blend shapes, tabelas binárias grandes (Players, ClubPlayer) sem colunas conhecidas, texturas Crunch, PVRTC ou da Nintendo Switch, modelos com compressão de malha, mods (emip), ficheiros divididos (`.split0`), hierarquia de GameObjects e dumps de MonoBehaviour sem árvore de tipos.

## Obter o APK

Na página **Releases** do repositório descarrega diretamente o APK (sem ZIP):
`UABE-Android-arm64.apk` para quase todos os telemóveis atuais, `UABE-Android-arm32.apk` para os muito antigos. Android 7.0 ou superior; permite a instalação de fontes desconhecidas.

O APK é assinado com uma chave de depuração temporária: ao passar de uma versão antiga, desinstala-a primeiro.

## Aviso

Usa sempre cópias dos ficheiros e respeita os termos e direitos dos jogos que analisas.

## Créditos e licença

Licença MIT. Os ficheiros `Core/AssetContainer.cs`, `Core/AssetImportExport.cs` e `Core/FileTypeDetector.cs`, as bibliotecas `AssetsTools.NET*.dll` e `classdata.tpk` vêm do UABEA (commit 057e2f6), © nesrak1. Ver [LICENSE](LICENSE).
