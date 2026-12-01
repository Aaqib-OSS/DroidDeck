/// O iframe da tela de configuração de um plugin. Só existe no navegador (o configurador do
/// PC); no celular o botão que o abriria nem aparece.
library;

export 'inspector_frame_stub.dart' if (dart.library.js_interop) 'inspector_frame_web.dart';
