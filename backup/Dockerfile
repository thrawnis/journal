FROM postgres:16-alpine
RUN apk add --no-cache gnupg tzdata
COPY backup.sh restore.sh /usr/local/bin/
RUN chmod +x /usr/local/bin/backup.sh /usr/local/bin/restore.sh \
    && ln -s /usr/local/bin/backup.sh /usr/local/bin/backup-now \
    && ln -s /usr/local/bin/restore.sh /usr/local/bin/restore
ENTRYPOINT ["/usr/local/bin/backup.sh"]
CMD ["schedule"]
