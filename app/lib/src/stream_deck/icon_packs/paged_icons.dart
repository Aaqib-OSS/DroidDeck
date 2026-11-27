import 'package:flutter/foundation.dart';

import 'icon_pack.dart';

/// Os ícones de uma busca, pedidos ao PC por páginas conforme a grade rola: há pacotes
/// com milhares. Uma busca nova é um objeto novo (o antigo é descartado).
class PagedIcons extends ChangeNotifier {
  PagedIcons(this._fetch, {this.pageSize = 100});

  /// Resposta de /api/iconpacks/{id}/icons.
  final Future<Map<String, dynamic>> Function(int offset, int limit) _fetch;
  final int pageSize;

  final _pages = <int, List<PackIcon>>{};
  final _loading = <int>{};
  final _failed = <int>{};
  bool _disposed = false;

  /// Quantos ícones a busca tem; null até a primeira resposta.
  int? total;

  /// Último erro; [retry] tenta de novo.
  Object? error;

  /// O ícone na posição [i], ou null enquanto a página dele não chega (e já a pede).
  PackIcon? operator [](int i) {
    final page = i ~/ pageSize;
    final items = _pages[page];
    if (items == null) {
      load(page);
      return null;
    }
    final at = i - page * pageSize;
    return at < items.length ? items[at] : null;
  }

  Future<void> load(int page) async {
    // Página que falhou só volta no retry: a grade pede a cada redesenho.
    if (_pages.containsKey(page) || _failed.contains(page) || !_loading.add(page)) {
      return;
    }
    try {
      final json = await _fetch(page * pageSize, pageSize);
      if (_disposed) return;
      total = (json['total'] as num).toInt();
      _pages[page] = [for (final item in json['items'] as List) PackIcon.fromJson(item)];
    } catch (e) {
      if (_disposed) return;
      _failed.add(page);
      error = e;
    } finally {
      _loading.remove(page);
    }
    notifyListeners();
  }

  void retry() {
    final again = _failed.toList();
    _failed.clear();
    error = null;
    notifyListeners();
    again.forEach(load);
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }
}
