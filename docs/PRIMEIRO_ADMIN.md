# Cadastro do primeiro administrador (Owner)

Não existe usuário ou senha de administrador no código. O primeiro Owner é uma conta normal, promovida porque o **ID único** dela foi informado na configuração do servidor — algo que só quem controla o servidor pode fazer.

## Passo a passo

1. Com a API rodando, crie a conta que será dona do servidor:

```powershell
$r = Invoke-RestMethod -Method Post http://localhost:8080/auth/register `
  -ContentType 'application/json' `
  -Body '{"username":"SeuNome","password":"uma-senha-forte-com-10+-caracteres"}'
$r.accountId      # anote este GUID
```

(Se a conta já existe, faça login em `/auth/login` e use o `accountId` da resposta.)

2. Informe o ID na configuração do servidor. Com Docker Compose, em `backend/.env`:

```
BOOTSTRAP_OWNER_ACCOUNT_ID=7e720d92-35f5-4f58-a6cc-455624f7d6fb
```

Sem Docker: variável de ambiente `Bootstrap__OwnerAccountId`.

3. Reinicie a API:

```powershell
docker compose up -d api
```

4. Faça login novamente. A resposta deve trazer `"role": "Owner"`. O log da API mostra:

```
Account SeuNome (7e72...) promoted to Owner via bootstrap configuration.
```

e o log de auditoria registra a ação `role.bootstrap_owner` com autor `system`.

## Depois do primeiro Owner

- Os demais cargos (Administrador, Moderador, Suporte) são atribuídos pelo Owner pelo painel: `PUT /admin/players/{id}/role`.
- As permissões de cada cargo são editáveis: `PUT /admin/roles/{cargo}`. O Owner sempre tem todas.
- Você pode manter o `BOOTSTRAP_OWNER_ACCOUNT_ID` configurado (ele garante que essa conta continue Owner mesmo se alguém mexer no banco) ou removê-lo; a promoção já está gravada.
- Se a conta do Owner for comprometida: troque a senha; se não for possível, configure o bootstrap com outra conta sua, reinicie e rebaixe a antiga pelo painel.

## Procedimento validado

Este fluxo foi executado na imagem Docker de produção com PostgreSQL: antes da configuração a conta recebia `403` em `/admin/players`; após definir o ID e reiniciar, o login retornou `Owner` e o painel respondeu normalmente.
