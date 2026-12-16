{{/* Rótulos comuns de uma peça. */}}
{{- define "budgetplus.labels" -}}
app.kubernetes.io/name: {{ . }}
app.kubernetes.io/part-of: budgetplus
{{- end }}

{{/* Connection string do banco de um serviço, pela chave em .Values.databases. */}}
{{- define "budgetplus.connectionString" -}}
{{- $db := index .root.Values.databases .key -}}
server={{ $db.host }};port=3306;database={{ $db.name }};user={{ include "budgetplus.dbUser" . }};password={{ $db.password }};
{{- end }}

{{/*
"true" se o banco de um serviço (root e key) fica na instância compartilhada (ADR-0038): mysql.shared, o banco do chart
(enabled) e fora de mysql.separate.
*/}}
{{- define "budgetplus.inSharedMysql" -}}
{{- $db := index .root.Values.databases .key -}}
{{- if and .root.Values.mysql.shared $db.enabled (not (has .key .root.Values.mysql.separate)) }}true{{ end -}}
{{- end }}

{{/* Usuário do banco de um serviço: o de .Values.databases, ou o nome da chave na instância compartilhada (ADR-0038). */}}
{{- define "budgetplus.dbUser" -}}
{{- $db := index .root.Values.databases .key -}}
{{- if include "budgetplus.inSharedMysql" . }}{{ .key }}{{ else }}{{ $db.user }}{{ end -}}
{{- end }}

{{/*
StatefulSet de um MySQL 8.4 com volume. Parâmetros: root, name, storage e
- key e db: um banco só (as variáveis MYSQL_* criam a base e o usuário dele), ou
- keys: a instância compartilhada (ADR-0038), com o ConfigMap mysql-init criando uma base e um usuário por chave.
*/}}
{{- define "budgetplus.mysql" -}}
{{- $root := .root -}}
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: {{ .name }}
  labels: {{- include "budgetplus.labels" .name | nindent 4 }}
spec:
  serviceName: {{ .name }}
  replicas: 1
  selector:
    matchLabels: {{- include "budgetplus.labels" .name | nindent 6 }}
  template:
    metadata:
      labels: {{- include "budgetplus.labels" .name | nindent 8 }}
    spec:
      containers:
        - name: mysql
          image: {{ $root.Values.images.mysql }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          ports:
            - { name: mysql, containerPort: 3306 }
          env:
            {{- if .keys }}
            - name: MYSQL_ROOT_PASSWORD
              valueFrom:
                secretKeyRef: { name: budgetplus-secrets, key: mysql-root-password }
            {{- range $key := .keys }}
            - name: {{ upper $key }}_DB_PASSWORD
              valueFrom:
                secretKeyRef: { name: budgetplus-secrets, key: {{ $key }}-db-password }
            {{- end }}
            {{- else }}
            - name: MYSQL_DATABASE
              value: {{ .db.name | quote }}
            - name: MYSQL_USER
              value: {{ .db.user | quote }}
            - name: MYSQL_PASSWORD
              valueFrom:
                secretKeyRef: { name: budgetplus-secrets, key: {{ .key }}-db-password }
            - name: MYSQL_ROOT_PASSWORD
              valueFrom:
                secretKeyRef: { name: budgetplus-secrets, key: {{ .key }}-db-root-password }
            {{- end }}
          readinessProbe:
            exec:
              command: ["sh", "-c", "mysqladmin ping -h 127.0.0.1 -uroot -p\"$MYSQL_ROOT_PASSWORD\" --silent"]
            initialDelaySeconds: 10
            periodSeconds: 10
            timeoutSeconds: 5
          volumeMounts:
            - { name: data, mountPath: /var/lib/mysql }
            {{- if .keys }}
            - { name: init, mountPath: /docker-entrypoint-initdb.d, readOnly: true }
            {{- end }}
      {{- if .keys }}
      volumes:
        - name: init
          configMap: { name: mysql-init }
      {{- end }}
  volumeClaimTemplates:
    - metadata:
        name: data
      spec:
        accessModes: ["ReadWriteOnce"]
        resources:
          requests:
            storage: {{ .storage }}
{{- end }}

{{/* Origens aceitas no CORS das APIs: o app e as extras. */}}
{{- define "budgetplus.corsEnv" -}}
- name: Cors__AllowedOrigins__0
  value: {{ .Values.public.appUrl | quote }}
{{- range $i, $origin := .Values.public.extraCorsOrigins }}
- name: Cors__AllowedOrigins__{{ add1 $i }}
  value: {{ $origin | quote }}
{{- end }}
{{- end }}

{{/*
Variáveis comuns às APIs .NET: ambiente, telemetria e validação do token do usuário. As chaves vêm do endereço interno
do provedor; o emissor validado é o público, com barra final (ADR-0036, decisão 3).
*/}}
{{- define "budgetplus.apiEnv" -}}
- name: ASPNETCORE_ENVIRONMENT
  value: Production
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: http://otel-collector:4317
- name: OTEL_METRIC_EXPORT_INTERVAL
  value: "15000"
- name: Jwt__Authority
  value: {{ printf "%s/" (trimSuffix "/" .Values.public.identityUrl) | quote }}
- name: Jwt__MetadataAddress
  value: http://identity:8080/.well-known/openid-configuration
- name: Jwt__Audience
  value: expense-tracking-api
{{ include "budgetplus.corsEnv" . }}
{{- end }}

{{/* Token de serviço (client credentials) no provedor, pelo endereço interno. */}}
{{/*
SMTP de uma API (o provedor e o reporting; BETA-4): o mesmo servidor, com o remetente de cada uma. Parâmetros: root e
from. A senha vem do Secret, só com smtp.user.
*/}}
{{- define "budgetplus.smtpEnv" -}}
{{- $s := .root.Values.smtp -}}
- name: Smtp__Host
  value: {{ $s.host | quote }}
- name: Smtp__Port
  value: {{ $s.port | quote }}
- name: Smtp__From
  value: {{ .from | quote }}
- name: Smtp__UseTls
  value: {{ $s.useTls | quote }}
{{- if $s.user }}
- name: Smtp__User
  value: {{ $s.user | quote }}
- name: Smtp__Password
  valueFrom:
    secretKeyRef: { name: budgetplus-secrets, key: smtp-password }
{{- end }}
{{- end }}

{{- define "budgetplus.serviceAuthEnv" -}}
- name: ServiceAuth__TokenEndpoint
  value: http://identity:8080/oauth/token
- name: ServiceAuth__ClientId
  value: expense-tracking-service
- name: ServiceAuth__ClientSecret
  valueFrom:
    secretKeyRef: { name: budgetplus-secrets, key: service-client-secret }
{{- end }}

{{/*
Deployment e Service de uma API .NET (porta 8080). Parâmetros:
- root, name, image;
- db: chave em .Values.databases, ou vazio;
- nodePort: vazio para só ClusterIP;
- env: YAML com as variáveis próprias da API;
- migrate: a API tem o modo "só migrar";
- replicas: réplicas da API (padrão 1);
- workerKeys: chaves (como variáveis) que desligam os workers da API;
- workerEnv: YAML com as variáveis que só os workers usam.
As probes usam os /health/live e /health/ready que todas as APIs têm. O init container espera a porta do banco.

Migrations (ADR-0036, decisão 6): com migrate e .Values.migrations.job, um Job por revisão do release roda a imagem com
"migrate" e as réplicas sobem com Database__MigrateOnStartup=false, depois de um init container "wait-migrations" que
espera o banco ficar sem migration pendente. Assim várias réplicas não migram ao mesmo tempo. Sem isso (o provedor, de
outro repositório), a API migra ao subir, como no compose, e fica com uma réplica.

Workers (ADR-0036, decisão 7): com workerKeys e .Values.workers.separate, a mesma imagem sobe em dois Deployments.
- "<name>": a API, atrás do Service, com as réplicas pedidas e os workers desligados (cada chave = false).
- "<name>-workers": uma réplica, estratégia Recreate (a versão velha para antes de a nova subir), fora do Service,
  com os workers ligados.
Sem a separação, a API roda os workers e fica com uma réplica.
*/}}
{{- define "budgetplus.api" -}}
{{- $root := .root -}}
{{- $name := .name -}}
{{- $replicas := int (default 1 .replicas) -}}
{{- $migrationJob := and .migrate $root.Values.migrations.job -}}
{{- $separate := and .workerKeys $root.Values.workers.separate -}}
{{- if and $separate (not $migrationJob) }}
{{- fail (printf "%s: workers.separate precisa de migrations.job (os dois Deployments migrariam ao mesmo tempo)" $name) }}
{{- end }}
{{- if and (gt $replicas 1) .workerKeys (not $separate) }}
{{- fail (printf "%s: mais de uma réplica precisa de workers.separate (os workers rodariam em cada réplica)" $name) }}
{{- end }}
{{- if and (gt $replicas 1) .db (not $migrationJob) }}
{{- fail (printf "%s: mais de uma réplica precisa do modo só migrar (migrations.job)" $name) }}
{{- end }}
{{- $base := list (include "budgetplus.apiEnv" $root) (trim .env) -}}
{{- if $migrationJob }}
{{- $base = append $base `- name: Database__MigrateOnStartup
  value: "false"` -}}
{{- end }}
{{- $apiEnv := $base -}}
{{- $workersEnv := $base -}}
{{- if .workerEnv }}{{ $workersEnv = append $workersEnv (trim .workerEnv) }}{{ end -}}
{{- if $separate }}
{{- range .workerKeys }}
{{- $apiEnv = append $apiEnv (printf "- name: %s\n  value: \"false\"" .) -}}
{{- end }}
{{- else }}
{{- $apiEnv = $workersEnv -}}
{{- end }}
{{- $deployment := dict "root" $root "image" .image "db" .db "migrationJob" $migrationJob -}}
{{- if $migrationJob }}
{{- $db := index $root.Values.databases .db -}}
apiVersion: batch/v1
kind: Job
metadata:
  # Nome por revisão: o template de um Job não muda, e cada helm upgrade roda as migrations da versão nova.
  name: {{ $name }}-migrate-{{ $root.Release.Revision }}
  labels: {{- include "budgetplus.labels" (printf "%s-migrate" $name) | nindent 4 }}
spec:
  backoffLimit: 6
  # Terminado, o Job sai sozinho depois de um dia: um upgrade que falha deixa o Job dele fora do histórico do Helm.
  ttlSecondsAfterFinished: 86400
  template:
    metadata:
      labels: {{- include "budgetplus.labels" (printf "%s-migrate" $name) | nindent 8 }}
    spec:
      restartPolicy: OnFailure
      initContainers:
        - name: wait-db
          image: {{ $root.Values.images.wait }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          command: ["sh", "-c", "until nc -z {{ $db.host }} 3306; do echo esperando {{ $db.host }}; sleep 2; done"]
      containers:
        - name: migrate
          image: {{ .image }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          args: ["migrate"]
          env: {{- join "\n" $base | nindent 12 }}
          resources: {{- toYaml $root.Values.apiResources | nindent 12 }}
---
{{- end }}
{{ include "budgetplus.apiDeployment" (merge (dict "name" $name "replicas" $replicas "env" (join "\n" $apiEnv)) $deployment) }}
{{- if $separate }}
---
{{ include "budgetplus.apiDeployment" (merge (dict "name" (printf "%s-workers" $name) "replicas" 1 "recreate" true "env" (join "\n" $workersEnv)) $deployment) }}
{{- end }}
---
apiVersion: v1
kind: Service
metadata:
  name: {{ $name }}
  labels: {{- include "budgetplus.labels" $name | nindent 4 }}
spec:
  type: {{ if .nodePort }}NodePort{{ else }}ClusterIP{{ end }}
  selector: {{- include "budgetplus.labels" $name | nindent 4 }}
  ports:
    - name: http
      port: 8080
      targetPort: http
      {{- if .nodePort }}
      nodePort: {{ .nodePort }}
      {{- end }}
{{- end }}

{{/* Um Deployment de API .NET: parâmetros root, name, image, db, migrationJob, env, replicas e recreate. */}}
{{- define "budgetplus.apiDeployment" -}}
{{- $root := .root -}}
apiVersion: apps/v1
kind: Deployment
metadata:
  name: {{ .name }}
  labels: {{- include "budgetplus.labels" .name | nindent 4 }}
spec:
  replicas: {{ .replicas }}
  {{- if .recreate }}
  strategy:
    type: Recreate
  {{- end }}
  selector:
    matchLabels: {{- include "budgetplus.labels" .name | nindent 6 }}
  template:
    metadata:
      labels: {{- include "budgetplus.labels" .name | nindent 8 }}
    spec:
      {{- if .db }}
      {{- $db := index $root.Values.databases .db }}
      initContainers:
        - name: wait-db
          image: {{ $root.Values.images.wait }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          command: ["sh", "-c", "until nc -z {{ $db.host }} 3306; do echo esperando {{ $db.host }}; sleep 2; done"]
        {{- if .migrationJob }}
        - name: wait-migrations
          image: {{ .image }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          args: ["wait-migrations"]
          env: {{- .env | nindent 12 }}
        {{- end }}
      {{- end }}
      containers:
        - name: {{ .name }}
          image: {{ .image }}
          imagePullPolicy: {{ $root.Values.imagePullPolicy }}
          ports:
            - { name: http, containerPort: 8080 }
          env: {{- .env | nindent 12 }}
          readinessProbe:
            httpGet: { path: /health/ready, port: http }
            periodSeconds: 10
            timeoutSeconds: 5
            failureThreshold: 3
          livenessProbe:
            httpGet: { path: /health/live, port: http }
            initialDelaySeconds: 30
            periodSeconds: 20
            timeoutSeconds: 5
            failureThreshold: 6
          resources: {{- toYaml $root.Values.apiResources | nindent 12 }}
{{- end }}
