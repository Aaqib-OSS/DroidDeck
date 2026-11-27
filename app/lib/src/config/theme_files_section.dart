import 'dart:convert';

import 'package:droiddeck/core/core.dart';
import 'package:droiddeck/src/stream_deck/backup/backup_file.dart';
import 'package:flutter/material.dart';

/// Os temas da tela Aparência (os do app e os instalados no PC), com importar, exportar
/// e excluir arquivos de tema.
class ThemeFilesSection extends StatefulWidget {
  const ThemeFilesSection({
    super.key,
    required this.builtIn,
    required this.cardBuilder,
  });

  /// Cartões dos temas que vêm no app.
  final List<Widget> builtIn;

  /// Cartão de um tema instalado; [onDelete] é nulo quando não dá para excluir.
  final Widget Function(ThemePreset theme, VoidCallback? onDelete) cardBuilder;

  @override
  State<ThemeFilesSection> createState() => _ThemeFilesSectionState();
}

class _ThemeFilesSectionState extends State<ThemeFilesSection> {
  bool _busy = false;

  ThemeController get _ctrl => ThemeController.instance;
  DroidDeckClient get _client => Injector.get<DroidDeckClient>();

  @override
  void initState() {
    super.initState();
    // Depois do primeiro frame: a lista muda um signal que a tela está lendo.
    WidgetsBinding.instance.addPostFrameCallback((_) => _sync());
  }

  Future<void> _sync() => _ctrl.syncInstalled(() => _client.getThemes());

  Future<void> _run(Future<String> Function() job) async {
    final messenger = ScaffoldMessenger.of(context);
    setState(() => _busy = true);
    try {
      final message = await job();
      if (message.isNotEmpty) {
        messenger.showSnackBar(SnackBar(content: Text(message)));
      }
    } catch (e) {
      messenger.showSnackBar(SnackBar(content: Text(_errorText(e))));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  static String _errorText(Object e) {
    if (e is DioException) {
      final data = e.response?.data;
      if (data is Map && data['error'] is String) return data['error'] as String;
      if (e.response == null) return tr('O PC não respondeu.');
      if (e.response!.statusCode == 404) {
        return tr('Atualize o DroidDeck no PC para usar temas instalados.');
      }
    }
    return friendlyError(e);
  }

  Future<void> _import() async {
    // Fora do _run: cancelar o seletor do navegador pode nunca responder, e os botões
    // ficariam travados.
    final bytes = await pickBackupFile(accept: '.json,application/json');
    if (bytes == null || !mounted) return;
    await _run(() async {
      final theme = themeFromJson(await _client.importTheme(bytes));
      await _sync();
      await _ctrl.update(_ctrl.settings.value.withPreset(theme));
      return tr('Tema "{name}" importado.', {'name': theme.name});
    });
  }

  Future<void> _export() async {
    final preset = _ctrl.settings.value.preset;
    final name = await showDialog<String>(
      context: context,
      builder: (_) => _NameDialog(
        initial: preset.installed ? preset.name : tr('Meu tema'),
      ),
    );
    if (name == null || name.trim().isEmpty || !mounted) return;
    await _run(() async {
      final theme = themeFromLook(_ctrl.settings.value, name);
      await saveBackupFile(
        utf8.encode(encodeThemeFile(theme)),
        'DroidDeck-${theme.id}.theme.json',
        mimeType: 'application/json',
        subject: tr('Tema do DroidDeck'),
      );
      return '';
    });
  }

  Future<void> _delete(ThemePreset theme) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(tr('Excluir tema {name}', {'name': theme.name})),
        content: Text(tr(
          'O tema sai do PC. Outros aparelhos que estejam usando este tema continuam '
          'com ele até escolher outro.',
        )),
        actions: [
          TextButton(
              onPressed: () => Navigator.pop(ctx, false),
              child: Text(tr('Cancelar'))),
          FilledButton(
              onPressed: () => Navigator.pop(ctx, true),
              child: Text(tr('Excluir'))),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    await _run(() async {
      try {
        await _client.deleteTheme(theme.id);
      } on DioException catch (e) {
        // Já tinha sido excluído por outro aparelho.
        if (e.response?.statusCode != 404) rethrow;
      }
      // Excluiu daqui o tema em uso: este aparelho volta ao padrão.
      if (_ctrl.settings.value.presetId == theme.id) {
        await _ctrl.update(_ctrl.settings.value.withPreset(kThemePresets.first));
      }
      await _sync();
      return '';
    });
  }

  static String _issueText(ContrastIssue issue) => switch (issue) {
        ContrastIssue.appText => tr('texto do app sobre o fundo'),
        ContrastIssue.tileText => tr('texto e ícones sobre os botões'),
        ContrastIssue.accent => tr('cor de destaque sobre o fundo'),
      };

  @override
  Widget build(BuildContext context) {
    final scheme = Theme.of(context).colorScheme;
    final muted = TextStyle(fontSize: 12, color: scheme.onSurfaceVariant);
    return Watch((context) {
      final s = _ctrl.settings.value;
      final onPc = _ctrl.installed.value;
      final current = s.preset;
      final onlyHere =
          current.installed && !(onPc?.any((t) => t.id == current.id) ?? false);
      final issues = themeContrastIssues(s);
      return Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Wrap(
            spacing: 12,
            runSpacing: 12,
            children: [
              ...widget.builtIn,
              for (final t in onPc ?? const <ThemePreset>[])
                widget.cardBuilder(t, _busy ? null : () => _delete(t)),
              // O tema em uso continua na lista mesmo sem o PC.
              if (onlyHere) widget.cardBuilder(current, null),
            ],
          ),
          // Só dá para dizer que não está no PC quando ele respondeu.
          if (onlyHere && onPc != null) ...[
            const SizedBox(height: 8),
            Text(
              tr(
                'O tema em uso não está neste PC. A cópia guardada neste aparelho '
                'continua valendo até você escolher outro.',
              ),
              style: muted,
            ),
          ],
          if (issues.isNotEmpty) ...[
            const SizedBox(height: 8),
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(Icons.warning_amber, size: 18, color: scheme.error),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    tr(
                      'Pouco contraste no visual escuro, pode ficar difícil de ler: {items}.',
                      {'items': issues.map(_issueText).join(', ')},
                    ),
                    style: const TextStyle(fontSize: 12),
                  ),
                ),
              ],
            ),
          ],
          const SizedBox(height: 12),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              if (canPickBackup)
                OutlinedButton.icon(
                  onPressed: _busy ? null : _import,
                  icon: const Icon(Icons.upload_file, size: 18),
                  label: Text(tr('Importar tema')),
                ),
              OutlinedButton.icon(
                onPressed: _busy ? null : _export,
                icon: const Icon(Icons.save_alt, size: 18),
                label: Text(tr('Exportar visual atual')),
              ),
            ],
          ),
          if (!canPickBackup) ...[
            const SizedBox(height: 8),
            Text(tr('Para importar um tema, use o configurador no PC.'), style: muted),
          ],
        ],
      );
    });
  }
}

/// Pede o nome do tema exportado.
class _NameDialog extends StatefulWidget {
  const _NameDialog({required this.initial});

  final String initial;

  @override
  State<_NameDialog> createState() => _NameDialogState();
}

class _NameDialogState extends State<_NameDialog> {
  late final _name = TextEditingController(text: widget.initial);

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  void _done() => Navigator.pop(context, _name.text);

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: Text(tr('Exportar visual atual')),
      content: TextField(
        controller: _name,
        autofocus: true,
        maxLength: kThemeNameMax,
        decoration: InputDecoration(labelText: tr('Nome')),
        onSubmitted: (_) => _done(),
      ),
      actions: [
        TextButton(
            onPressed: () => Navigator.pop(context), child: Text(tr('Cancelar'))),
        FilledButton(onPressed: _done, child: Text(tr('Exportar'))),
      ],
    );
  }
}
