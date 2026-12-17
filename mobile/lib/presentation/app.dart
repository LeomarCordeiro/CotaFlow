import 'dart:async';

import 'package:material_ui/material_ui.dart';

import '../application/cotaflow_api.dart';
import '../application/oidc_login.dart';
import 'proposals_screen.dart';

const ink = Color(0xff132d2a);
const brand = Color(0xff17675a);
const canvas = Color(0xfff3f6f3);

final class CotaFlowApp extends StatefulWidget {
  const CotaFlowApp({super.key, required this.api, this.oidc});
  final CotaFlowApi api;
  final OidcLogin? oidc;

  @override
  State<CotaFlowApp> createState() => _CotaFlowAppState();
}

class _CotaFlowAppState extends State<CotaFlowApp> {
  Session? _session;
  Timer? _expiry;
  String? _notice;

  void _start(Session session) {
    _expiry?.cancel();
    final remaining = session.expiresAt.difference(DateTime.now());
    if (remaining <= Duration.zero) {
      _end(expired: true);
      return;
    }
    _expiry = Timer(remaining, () => _end(expired: true));
    setState(() {
      _session = session;
      _notice = null;
    });
  }

  void _end({bool expired = false}) {
    _expiry?.cancel();
    if (!mounted) return;
    setState(() {
      _session = null;
      _notice = expired ? const ApiException(ApiFailure.expired).message : null;
    });
  }

  @override
  void dispose() {
    _expiry?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final session = _session;
    final colors = ColorScheme.fromSeed(
      seedColor: brand,
      primary: brand,
      onSurface: ink,
    );
    return MaterialApp(
      title: 'CotaFlow',
      debugShowCheckedModeBanner: false,
      locale: const Locale('pt', 'BR'),
      supportedLocales: const [Locale('pt', 'BR')],
      localizationsDelegates: GlobalMaterialLocalizations.delegates,
      theme: ThemeData(
        colorScheme: colors,
        useMaterial3: true,
        scaffoldBackgroundColor: canvas,
        inputDecorationTheme: InputDecorationTheme(
          filled: true,
          fillColor: Colors.white,
          border: OutlineInputBorder(borderRadius: BorderRadius.circular(14)),
          enabledBorder: OutlineInputBorder(
            borderRadius: BorderRadius.circular(14),
            borderSide: const BorderSide(color: Color(0xffccd9d2)),
          ),
        ),
      ),
      home: session == null
          ? _LoginScreen(
              api: widget.api,
              oidc: widget.oidc,
              onLogin: _start,
              notice: _notice,
            )
          : ProposalsScreen(
              api: widget.api,
              session: session,
              onLogout: _end,
              onExpired: () => _end(expired: true),
            ),
    );
  }
}

class _LoginScreen extends StatefulWidget {
  const _LoginScreen({
    required this.api,
    required this.onLogin,
    this.oidc,
    this.notice,
  });
  final CotaFlowApi api;
  final OidcLogin? oidc;
  final ValueChanged<Session> onLogin;
  final String? notice;

  @override
  State<_LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends State<_LoginScreen> {
  final _form = GlobalKey<FormState>();
  final _name = TextEditingController();
  final _password = TextEditingController();
  bool _busy = false;
  bool _visible = false;
  String? _error;

  Future<void> _submit() async {
    final oidc = widget.oidc;
    if (_busy || (oidc == null && !_form.currentState!.validate())) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    FocusScope.of(context).unfocus();
    try {
      final session = oidc == null
          ? await widget.api.login(_name.text.trim(), _password.text)
          : await oidc.signIn();
      if (!mounted) return;
      _password.clear();
      widget.onLogin(session);
    } on ApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } on OidcLoginException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  void dispose() {
    _name.dispose();
    _password.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final text = Theme.of(context).textTheme;
    final error = _error ?? widget.notice;
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.symmetric(horizontal: 24, vertical: 28),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 440),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Container(
                    padding: const EdgeInsets.all(25),
                    decoration: BoxDecoration(
                      borderRadius: BorderRadius.circular(24),
                      gradient: const LinearGradient(
                        colors: [ink, Color(0xff215b4d)],
                      ),
                    ),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        const Icon(
                          Icons.account_balance_wallet_outlined,
                          color: Color(0xffbdebd9),
                          size: 30,
                        ),
                        const SizedBox(height: 27),
                        Text(
                          'CotaFlow',
                          style: text.headlineMedium!.copyWith(
                            color: Colors.white,
                            fontWeight: FontWeight.w800,
                          ),
                        ),
                        const SizedBox(height: 6),
                        const Text(
                          'Consulta de propostas',
                          style: TextStyle(
                            color: Color(0xffcde7dd),
                            fontSize: 16,
                          ),
                        ),
                      ],
                    ),
                  ),
                  const SizedBox(height: 28),
                  Text(
                    'Acesse sua conta',
                    style: text.headlineSmall!.copyWith(
                      fontWeight: FontWeight.w700,
                    ),
                  ),
                  const SizedBox(height: 18),
                  Form(
                    key: _form,
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        if (widget.oidc == null) ...[
                          TextFormField(
                            key: const Key('login-username'),
                            controller: _name,
                            enabled: !_busy,
                            textInputAction: TextInputAction.next,
                            autocorrect: false,
                            decoration: const InputDecoration(
                              labelText: 'Usuário',
                              prefixIcon: Icon(Icons.person_outline),
                            ),
                            validator: (value) =>
                                value == null || value.trim().isEmpty
                                ? 'Informe o usuário.'
                                : null,
                          ),
                          const SizedBox(height: 12),
                          TextFormField(
                            key: const Key('login-password'),
                            controller: _password,
                            enabled: !_busy,
                            obscureText: !_visible,
                            enableSuggestions: false,
                            autocorrect: false,
                            onFieldSubmitted: (_) => _submit(),
                            decoration: InputDecoration(
                              labelText: 'Senha',
                              prefixIcon: const Icon(Icons.lock_outline),
                              suffixIcon: IconButton(
                                tooltip: _visible
                                    ? 'Ocultar senha'
                                    : 'Mostrar senha',
                                icon: Icon(
                                  _visible
                                      ? Icons.visibility_off_outlined
                                      : Icons.visibility_outlined,
                                ),
                                onPressed: _busy
                                    ? null
                                    : () =>
                                          setState(() => _visible = !_visible),
                              ),
                            ),
                            validator: (value) => value == null || value.isEmpty
                                ? 'Informe a senha.'
                                : null,
                          ),
                        ],
                        if (error != null) ...[
                          const SizedBox(height: 12),
                          Semantics(
                            liveRegion: true,
                            child: Text(
                              error,
                              style: TextStyle(
                                color: Theme.of(context).colorScheme.error,
                              ),
                            ),
                          ),
                        ],
                        const SizedBox(height: 20),
                        SizedBox(
                          height: 50,
                          child: FilledButton(
                            key: const Key('login-submit'),
                            onPressed: _busy ? null : _submit,
                            child: Text(
                              _busy
                                  ? 'Entrando…'
                                  : widget.oidc == null
                                  ? 'Entrar'
                                  : 'Entrar com o provedor de identidade',
                            ),
                          ),
                        ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
