/// switchToProfile de um plugin: o PC diz só qual perfil abrir, ou "voltar" (sem perfil).
/// Quem sabe para onde voltar é este aparelho: o PC não fica sabendo que perfil está aberto.
class PluginProfileSwitch {
  /// O plugin da última troca e o perfil que estava aberto antes da primeira.
  String? _plugin;
  String? _previous;

  /// O perfil a abrir para um aviso do PC, ou null para não mexer em nada.
  String? apply({
    required String plugin,
    required String? profileId,
    required String? current,
    required bool Function(String id) exists,
  }) {
    if (profileId != null) {
      if (!exists(profileId) || profileId == current) return null;
      // Trocas seguidas (de uma página para outra, ou de outro plugin) guardam a origem.
      if (_plugin == null) _previous = current;
      _plugin = plugin;
      return profileId;
    }
    // "Voltar" só vale para quem trouxe o deck até aqui.
    if (_plugin != plugin) return null;
    final back = _previous;
    reset();
    return back != null && exists(back) ? back : null;
  }

  /// A pessoa escolheu outro perfil: não há mais para onde voltar sozinho.
  void reset() {
    _plugin = null;
    _previous = null;
  }
}
