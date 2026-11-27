/// Um pacote de ícones instalado no PC (ver IconPackService no PC).
class IconPack {
  const IconPack({
    required this.id,
    required this.name,
    this.author = '',
    this.version = '',
    this.url = '',
    this.hasLicense = false,
    this.count = 0,
    this.skippedUnsupported = 0,
    this.skippedTooLarge = 0,
    this.skippedUnsafe = 0,
    this.skippedInvalid = 0,
  });

  factory IconPack.fromJson(Object? json) {
    final map = json as Map;
    final skipped = (map['skipped'] as Map?) ?? const {};
    int number(Object? v) => (v as num?)?.toInt() ?? 0;
    return IconPack(
      id: map['id'] as String,
      name: map['name'] as String,
      author: map['author'] as String? ?? '',
      version: map['version'] as String? ?? '',
      url: map['url'] as String? ?? '',
      hasLicense: map['hasLicense'] == true,
      count: number(map['count']),
      skippedUnsupported: number(skipped['unsupported']),
      skippedTooLarge: number(skipped['tooLarge']),
      skippedUnsafe: number(skipped['unsafe']),
      skippedInvalid: number(skipped['invalid']),
    );
  }

  final String id;
  final String name;
  final String author;
  final String version;
  final String url;
  final bool hasLicense;
  final int count;

  /// Ícones do pacote que ficaram de fora na importação, por motivo.
  final int skippedUnsupported;
  final int skippedTooLarge;
  final int skippedUnsafe;
  final int skippedInvalid;

  int get skipped =>
      skippedUnsupported + skippedTooLarge + skippedUnsafe + skippedInvalid;
}

/// Um ícone numa listagem; [index] é o endereço da imagem dentro do pacote.
class PackIcon {
  const PackIcon({required this.index, required this.name, required this.type});

  factory PackIcon.fromJson(Object? json) {
    final map = json as Map;
    return PackIcon(
      index: (map['index'] as num).toInt(),
      name: map['name'] as String? ?? '',
      type: map['type'] as String? ?? '',
    );
  }

  final int index;
  final String name;

  /// 'png', 'jpg', 'gif', 'webp' ou 'svg'.
  final String type;
}
