import 'dart:async';

import 'package:flutter/material.dart' hide Page;

import '../data/api.dart';
import 'common.dart';
import 'theme.dart';

class _Entry extends StatefulWidget {
  const _Entry({
    super.key,
    required this.heading,
    required this.help,
    required this.fields,
    required this.action,
    required this.submit,
    this.footer,
    this.top,
  });
  final String heading, help, action;
  final List<({String label, bool secret, TextEditingController text, Iterable<String> hints})> fields;
  final Future<void> Function() submit;
  final Widget? footer, top;
  @override
  State<_Entry> createState() => _EntryState();
}

class _EntryState extends State<_Entry> {
  bool _busy = false;
  String? _error;

  Future<void> _submit() async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.submit();
    } on ApiError catch (e) {
      _error = e.message;
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final problem = _error ?? SessionScope.of(context).notice;
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: SizedBox(
              width: 380,
              child: AutofillGroup(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    const Align(alignment: Alignment.centerLeft, child: TagLabel('Custodia', large: true)),
                    const SizedBox(height: 28),
                    Text(widget.heading, style: Theme.of(context).textTheme.headlineSmall),
                    const SizedBox(height: 6),
                    Text(widget.help, style: const TextStyle(color: Palette.quiet)),
                    const SizedBox(height: 20),
                    ?widget.top,
                    for (final (i, f) in widget.fields.indexed)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 12),
                        child: TextField(
                          controller: f.text,
                          obscureText: f.secret,
                          autofocus: i == 0,
                          autocorrect: false,
                          autofillHints: f.hints,
                          enableSuggestions: false,
                          textInputAction: i == widget.fields.length - 1 ? TextInputAction.go : TextInputAction.next,
                          decoration: InputDecoration(labelText: f.label),
                          onSubmitted: i == widget.fields.length - 1 ? (_) => _submit() : null,
                        ),
                      ),
                    if (problem != null)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 12),
                        child: Text(problem, style: const TextStyle(color: Palette.bad)),
                      ),
                    FilledButton(
                      onPressed: _busy ? null : _submit,
                      child: Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Text(widget.action)),
                    ),
                    ?widget.footer,
                  ],
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class ConnectPage extends StatefulWidget {
  const ConnectPage({super.key});
  @override
  State<ConnectPage> createState() => _ConnectPageState();
}

class _ConnectPageState extends State<ConnectPage> {
  final _address = TextEditingController();
  @override
  void dispose() {
    _address.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => _Entry(
    key: const ValueKey('connect'),
    heading: 'Connect to your server',
    help: 'Enter the address your organisation uses for Custodia.',
    fields: [
      (label: 'Server address', secret: false, text: _address, hints: const [AutofillHints.url]),
    ],
    action: 'Connect',
    submit: () => context.session.connect(_address.text),
    footer: isDesktop
        ? Padding(
            padding: const EdgeInsets.only(top: 12),
            child: TextButton(
              onPressed: () => attempt(context, context.session.openLocal),
              child: const Text('Use on this computer only, without a server'),
            ),
          )
        : null,
  );
}

class SignInPage extends StatefulWidget {
  const SignInPage({super.key});
  @override
  State<SignInPage> createState() => _SignInPageState();
}

class _SignInPageState extends State<SignInPage> {
  final _name = TextEditingController(), _password = TextEditingController();
  String? _provider, _problem;
  bool _waiting = false, _asked = false;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_asked) return;
    _asked = true;
    unawaited(
      context.session.singleSignOn().then((name) {
        if (mounted) setState(() => _provider = name);
      }),
    );
  }

  @override
  void dispose() {
    _name.dispose();
    _password.dispose();
    super.dispose();
  }

  Future<void> _useBrowser() async {
    setState(() {
      _waiting = true;
      _problem = null;
    });
    try {
      await context.session.signInWithBrowser();
    } on ApiError catch (e) {
      _problem = e.message;
    } finally {
      if (mounted) setState(() => _waiting = false);
    }
  }

  @override
  Widget build(BuildContext context) => _Entry(
    key: const ValueKey('sign-in'),
    heading: 'Sign in',
    help: context.session.server?.host ?? '',
    top: _provider == null
        ? null
        : Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              if (_waiting) ...[
                const Text('Finish signing in in your browser.'),
                TextButton(onPressed: context.session.browser.cancel, child: const Text('Cancel')),
              ] else
                FilledButton(
                  onPressed: _useBrowser,
                  child: Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Text('Sign in with $_provider')),
                ),
              if (_problem != null)
                Padding(
                  padding: const EdgeInsets.only(top: 12),
                  child: Text(_problem!, style: const TextStyle(color: Palette.bad)),
                ),
              const Padding(
                padding: EdgeInsets.symmetric(vertical: 16),
                child: Text('Or use a Custodia password', style: TextStyle(color: Palette.quiet)),
              ),
            ],
          ),
    fields: [
      (label: 'User name', secret: false, text: _name, hints: const [AutofillHints.username]),
      (label: 'Password', secret: true, text: _password, hints: const [AutofillHints.password]),
    ],
    action: 'Sign in',
    submit: () => context.session.signIn(_name.text.trim(), _password.text),
    footer: Padding(
      padding: const EdgeInsets.only(top: 12),
      child: TextButton(onPressed: context.session.changeServer, child: const Text('Use a different server')),
    ),
  );
}
