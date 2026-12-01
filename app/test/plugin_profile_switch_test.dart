import 'package:droiddeck/src/plugins/plugin_models.dart';
import 'package:droiddeck/src/plugins/plugin_profile_switch.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  const all = {'meu', 'a1', 'a2', 'b1'};
  bool exists(String id) => all.contains(id);

  String? apply(PluginProfileSwitch s, String plugin, String? id, String current) =>
      s.apply(plugin: plugin, profileId: id, current: current, exists: exists);

  test('troca e volta para onde estava, mesmo depois de várias páginas', () {
    final s = PluginProfileSwitch();
    expect(apply(s, 'a', 'a1', 'meu'), 'a1');
    expect(apply(s, 'a', 'a2', 'a1'), 'a2');
    expect(apply(s, 'a', null, 'a2'), 'meu');
    expect(apply(s, 'a', null, 'meu'), isNull);
  });

  test('voltar só vale para o plugin que trouxe o deck até aqui', () {
    final s = PluginProfileSwitch();
    expect(apply(s, 'a', null, 'meu'), isNull);
    apply(s, 'a', 'a1', 'meu');
    expect(apply(s, 'b', null, 'a1'), isNull);
    expect(apply(s, 'b', 'b1', 'a1'), 'b1');
    expect(apply(s, 'a', null, 'b1'), isNull);
    expect(apply(s, 'b', null, 'b1'), 'meu');
  });

  test('depois de a pessoa trocar de página não volta sozinho', () {
    final s = PluginProfileSwitch();
    apply(s, 'a', 'a1', 'meu');
    s.reset();
    expect(apply(s, 'a', null, 'a2'), isNull);
  });

  test('perfil que o aparelho não conhece é ignorado', () {
    final s = PluginProfileSwitch();
    expect(apply(s, 'a', 'sumiu', 'meu'), isNull);
    expect(apply(s, 'a', null, 'meu'), isNull);
  });

  test('os perfis do plugin vêm da lista do PC', () {
    final plugin = PluginInfo.fromJson({
      'id': 'a',
      'profiles': [
        {'name': 'profiles/main', 'installed': false, 'requested': true},
      ],
    });
    expect(plugin.profiles.single.name, 'profiles/main');
    expect(plugin.profiles.single.requested, isTrue);
    expect(plugin.profiles.single.installed, isFalse);
    expect(PluginInfo.fromJson({'id': 'a'}).profiles, isEmpty);
  });
}
