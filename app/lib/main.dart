import 'package:flutter/material.dart';

import 'data/session.dart';
import 'ui/common.dart';
import 'ui/shell.dart';
import 'ui/sign_in.dart';
import 'ui/theme.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(CustodiaApp(session: Session(DeviceVault())..start()));
}

class CustodiaApp extends StatelessWidget {
  const CustodiaApp({super.key, required this.session});
  final Session session;

  @override
  Widget build(BuildContext context) => SessionScope(
    session: session,
    child: MaterialApp(
      title: 'Custodia',
      theme: buildTheme(),
      debugShowCheckedModeBanner: false,
      builder: (context, child) => Listener(
        behavior: HitTestBehavior.translucent,
        onPointerDown: (_) => session.touched(),
        child: Focus(
          canRequestFocus: false,
          onKeyEvent: (_, _) {
            session.touched();
            return KeyEventResult.ignored;
          },
          child: Actions(
            actions: {
              // Flutter leaves the keyboard open on phones and tablets. A tap in another text field does not count as outside.
              if (!isDesktop)
                EditableTextTapOutsideIntent: CallbackAction<EditableTextTapOutsideIntent>(
                  onInvoke: (tap) {
                    tap.focusNode.unfocus();
                    return null;
                  },
                ),
            },
            child: child!,
          ),
        ),
      ),
      home: const _Home(),
    ),
  );
}

class _Home extends StatelessWidget {
  const _Home();
  @override
  Widget build(BuildContext context) => switch (SessionScope.of(context).stage) {
    Stage.starting => const Scaffold(body: Center(child: CircularProgressIndicator())),
    Stage.connect => const ConnectPage(),
    Stage.signIn => const SignInPage(),
    Stage.ready => const Shell(),
  };
}
