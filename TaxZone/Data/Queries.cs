namespace TaxZone.Data
{
    public static class Queries
    {
        public const string qtdNotasMsa = @" WITH notas AS (
                                                SELECT COD_ESTAB,  NUM_DOCFIS, MAX(CASE WHEN SITUACAO = 'S' THEN 1 ELSE 0 END) CANCELADA
                                                FROM SAFX42
                                                WHERE DTH_INCLUSAO IS NOT NULL
                                                  AND COD_EMPRESA = {0}
                                                  AND COD_ESTAB IN ({2})
                                                  AND DAT_FISCAL BETWEEN '{3}' and '{4}'
                                                  {5}
                                                GROUP BY COD_ESTAB, NUM_DOCFIS
                                            )
                                            SELECT '{1}' EMPRESA, TIPO, TOTAL, COD_ESTAB
                                            FROM (
                                                SELECT COD_ESTAB,
                                                       COUNT(*) TOTAL_NOTAS,
                                                       NULLIF(SUM(CANCELADA), 0) TOTAL_CANC
                                                FROM notas
                                                GROUP BY COD_ESTAB
                                            )
                                            UNPIVOT EXCLUDE NULLS (
                                                TOTAL FOR TIPO IN (
                                                    TOTAL_NOTAS AS 'NOTAS',
                                                    TOTAL_CANC AS 'CANC'
                                                )
                                            )";

        public const string qtdItensMsa = @" select '{1}'  EMPRESA,'ITENS' TIPO, count(1) TOTAL, COD_ESTAB
                                            from (  select COD_ESTAB,DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS, NUM_ITEM
                                                    from safx43 
                                                    where   DTH_INCLUSAO is not null and
                                                            COD_EMPRESA = {0} and
                                                            COD_ESTAB in ({2}) and
                                                            DAT_FISCAL between '{3}' and '{4}'
                                                            {5}
                                                    group by COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS, NUM_ITEM
                                            ) 
                                            group by COD_ESTAB";

        public const string qtdNotasMsa_old = @" select '{1}' EMPRESA, 'NOTAS', count(1) TOTAL , COD_ESTAB
                                            from (  SELECT  COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS
                                                    FROM safx42
                                                    where   DTH_INCLUSAO is not null and
                                                            COD_EMPRESA = {0} and
                                                            COD_ESTAB in ({2}) and
                                                            DAT_FISCAL between '{3}' and '{4}'
                                                    group by COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS
                                                    )
                                            group by COD_ESTAB

                                            union all

                                            select '{1}'  EMPRESA,'ITENS', count(1) TOTAL, COD_ESTAB 
                                            from (  select COD_ESTAB,DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS, NUM_ITEM
                                                    from safx43 
                                                    where   DTH_INCLUSAO is not null and
                                                            COD_EMPRESA = {0} and
                                                            COD_ESTAB in ({2}) and
                                                            DAT_FISCAL between '{3}' and '{4}'
                                                    group by COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS, NUM_ITEM
                                            ) 
                                            group by COD_ESTAB

                                            union all

                                            select '{1}' EMPRESA, 'CANC', count(1) TOTAL, COD_ESTAB 
                                            from (  select COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS
                                                    from safx42 
                                                    where   situacao = 'S' and
                                                            DTH_INCLUSAO is not null and
                                                            COD_EMPRESA = {0} and
                                                            COD_ESTAB in ({2}) and
                                                            DAT_FISCAL between '{3}' and '{4}'
                                                    group by COD_ESTAB, DAT_FISCAL, IND_FIS_JUR, COD_FIS_JUR, NUM_DOCFIS
                                            ) 
                                            group by COD_ESTAB
                                            order by 4, 2 desc";

        public const string qtdNotasFarMesFechado = @"select '{2}' EMPRESA, 'NOTAS' TIPO, count(1) TOTAL, codfil COD_ESTAB
                                            from CAPA_NF_SPED_{0}_{1} a
                                            where CODMDE_DOC = 66 
                                            group by codfil

                                            union all

                                            select '{2}' EMPRESA, 'ITENS' TIPO, count(1) TOTAL, a.codfil COD_ESTAB
                                            from CAPA_NF_SPED_{0}_{1} a,
                                                 ITEM_NF_SPED_{0}_{1} b
                                            where   a.CODEMP = b.CODEMP
                                                    and a.CODFIL=b.CODFIL
                                                    and a.DATEMI=b.DATEMI
                                                    and a.IDTPSS=b.IDTPSS
                                                    and a.CODDTN=b.CODDTN
                                                    and a.NUMDOC_FSC=b.NUMDOC_FSC
                                                    and a.NUMser=b.NUMser
                                                    and a.CODMDE_DOC = 66 
                                                    group by a.codfil

                                            union all

                                            select '{2}' EMPRESA, 'CANC' TIPO,count(1) TOTAL, codfil COD_ESTAB
                                            from CAPA_NF_SPED_{0}_{1} a
                                            where DATCAN is not null AND CODMDE_DOC = 66
                                            group by codfil
                                                
                                            union all

                                            SELECT '{2}' EMPRESA, 'ICMS' TIPO, SUM(
                                            CASE 
                                                WHEN DATCAN IS NULL 
                                                THEN DECODE(INDADC_DCT, 'A', B.VLRICMS, B.VLRICMS * (-1)) 
                                                ELSE 0 
                                            END
                                                    ) TOTAL, A.CODFIL COD_ESTAB
                                            FROM CAPA_NF_SPED_{0}_{1} A,
                                                 ITEM_NF_SPED_{0}_{1} B
                                            WHERE A.CODEMP = B.CODEMP
                                              AND A.CODFIL = B.CODFIL
                                              AND A.DATEMI = B.DATEMI
                                              AND A.IDTPSS = B.IDTPSS
                                              AND A.CODDTN = B.CODDTN
                                              AND A.NUMDOC_FSC = B.NUMDOC_FSC
                                              AND A.NUMSER = B.NUMSER
                                              AND A.CODMDE_DOC = '66'
                                            GROUP BY A.CODFIL            
                                
                                            order by 4, 2 desc";

        public const string qtdNotasFarMesAberto = @"select '{2}' EMPRESA, 'NOTAS' TIPO, count(1) TOTAL, codfil COD_ESTAB
                                            from CAPA_NF_SPED a
                                            where CODMDE_DOC = 66 and TRUNC(DATEMI) BETWEEN '{0}' AND '{1}'
                                            group by codfil

                                            union all

                                            select '{2}' EMPRESA, 'ITENS' TIPO, count(1) TOTAL, a.codfil COD_ESTAB
                                            from CAPA_NF_SPED a,
                                                 ITEM_NF_SPED b
                                            where   a.CODEMP = b.CODEMP
                                                    and a.CODFIL=b.CODFIL
                                                    and a.DATEMI=b.DATEMI
                                                    and a.IDTPSS=b.IDTPSS
                                                    and a.CODDTN=b.CODDTN
                                                    and a.NUMDOC_FSC=b.NUMDOC_FSC
                                                    and a.NUMser=b.NUMser
                                                    and a.CODMDE_DOC = 66
                                                    and TRUNC(a.DATEMI) BETWEEN '{0}' AND '{1}'
                                                    group by a.codfil


                                            union all

                                            select '{2}' EMPRESA, 'CANC' TIPO,count(1) TOTAL, codfil COD_ESTAB
                                            from CAPA_NF_SPED a
                                            where DATCAN is not null AND CODMDE_DOC = 66 and TRUNC(DATEMI) BETWEEN '{0}' AND '{1}'
                                            group by codfil

                                            union all

                                            SELECT '{2}' EMPRESA, 'ICMS' TIPO,   SUM(
                                                        CASE 
                                                            WHEN DATCAN IS NULL 
                                                            THEN DECODE(INDADC_DCT, 'A', B.VLRICMS, B.VLRICMS * (-1)) 
                                                            ELSE 0 
                                                        END
                                                    ) TOTAL, A.CODFIL COD_ESTAB
                                            FROM CAPA_NF_SPED A,
                                                 ITEM_NF_SPED B
                                            WHERE A.CODEMP = B.CODEMP
                                              AND A.CODFIL = B.CODFIL
                                              AND A.DATEMI = B.DATEMI
                                              AND A.IDTPSS = B.IDTPSS
                                              AND A.CODDTN = B.CODDTN
                                              AND A.NUMDOC_FSC = B.NUMDOC_FSC
                                              AND A.NUMSER = B.NUMSER
                                              AND A.CODMDE_DOC = '66'
                                              AND TRUNC(A.DATEMI) BETWEEN BETWEEN '{0}' AND '{1}'
                                            GROUP BY A.CODFIL
                                
                                            order by 4, 2 desc";

        public const string queryIcmsSifar = @"SELECT  A.CODFIL, SUM(
                                            CASE 
                                                WHEN DATCAN IS NULL 
                                                THEN DECODE(INDADC_DCT, 'A', B.VLRICMS, B.VLRICMS * (-1)) 
                                                ELSE 0 
                                            END
                                        ) ICMS
                                FROM CAPA_NF_SPED_{0}_{1} A,
                                     ITEM_NF_SPED_{0}_{1} B
                                WHERE A.CODEMP = B.CODEMP
                                  AND A.CODFIL = B.CODFIL
                                  AND A.DATEMI = B.DATEMI
                                  AND A.IDTPSS = B.IDTPSS
                                  AND A.CODDTN = B.CODDTN
                                  AND A.NUMDOC_FSC = B.NUMDOC_FSC
                                  AND A.NUMSER = B.NUMSER
                                  AND A.CODMDE_DOC = '66'
                                GROUP BY A.CODFIL";

        public const string queryIcmsSifarMesAberto = @"SELECT  A.CODFIL, SUM(
                                            CASE 
                                                WHEN DATCAN IS NULL 
                                                THEN DECODE(INDADC_DCT, 'A', B.VLRICMS, B.VLRICMS * (-1)) 
                                                ELSE 0 
                                            END
                                        ) ICMS
                                FROM CAPA_NF_SPED A,
                                     ITEM_NF_SPED B
                                WHERE A.CODEMP = B.CODEMP
                                  AND A.CODFIL = B.CODFIL
                                  AND A.DATEMI = B.DATEMI
                                  AND A.IDTPSS = B.IDTPSS
                                  AND A.CODDTN = B.CODDTN
                                  AND A.NUMDOC_FSC = B.NUMDOC_FSC
                                  AND A.NUMSER = B.NUMSER
                                  AND A.CODMDE_DOC = '66'
                                GROUP BY A.CODFIL";

        public const string queryIcmsSifarMesAbertoPopulaTabela = @"SELECT '{2}' EMPRESA, 'ICMS' TIPO,   SUM(
                                                        CASE 
                                                            WHEN DATCAN IS NULL 
                                                            THEN DECODE(INDADC_DCT, 'A', B.VLRICMS, B.VLRICMS * (-1)) 
                                                            ELSE 0 
                                                        END
                                                    ) TOTAL, TO_CHAR(A.CODFIL) COD_ESTAB
                                            FROM CAPA_NF_SPED A,
                                                 ITEM_NF_SPED B
                                            WHERE A.CODEMP = B.CODEMP
                                              AND A.CODFIL = B.CODFIL
                                              AND A.DATEMI = B.DATEMI
                                              AND A.IDTPSS = B.IDTPSS
                                              AND A.CODDTN = B.CODDTN
                                              AND A.NUMDOC_FSC = B.NUMDOC_FSC
                                              AND A.NUMSER = B.NUMSER
                                              AND A.CODMDE_DOC = '66'
                                              AND TRUNC(A.DATEMI) BETWEEN '{0}' AND '{1}'
                                            GROUP BY A.CODFIL
                                
                                            order by 4, 2 desc";


        public const string canceladasFarMesAberto = "select NUMDOC_FSC from capa_nf_sped where datcan is not null";
        public const string canceladasFarMesFechado = "select NUMDOC_FSC from capa_nf_sped_{0}_{1} where datcan is not null";

        public const string validaExistenciaNota = "select numcod_fsc from capa_nf_sped_{0}_{1}";


        public const string pendentesSafx42 = @"SELECT COUNT(1)
                                                FROM SAFX42
                                                WHERE DTH_INCLUSAO IS NULL
                                                  AND COD_EMPRESA = '{0}'
                                                  AND COD_ESTAB IN ({1})
                                                  AND ({2})
                                                  AND DAT_FISCAL BETWEEN '{3}' and '{4}'";

        public const string pendentesSafx43 = @"SELECT COUNT(1)
                                                FROM SAFX43
                                                WHERE DTH_INCLUSAO IS NULL
                                                  AND COD_EMPRESA = '{0}'
                                                  AND COD_ESTAB IN ({1})
                                                  AND ({2})
                                                  AND DAT_FISCAL BETWEEN '{3}' and '{4}'";

        public const string pendentesSafx04 = @"SELECT COUNT(1)
                                                FROM SAFX04
                                                WHERE DTH_INCLUSAO IS NULL
                                                   AND ({0})";

        public const string pendentesSafx2013 = @"SELECT COUNT(1)
                                                  FROM SAFX2013
                                                  WHERE DTH_INCLUSAO IS NULL
                                                     AND {0}";

    }
}
